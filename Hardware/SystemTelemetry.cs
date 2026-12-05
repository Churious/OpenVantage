using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.ServiceProcess;

namespace OpenVantage.Hardware;

public sealed record StaticSystemInfo(string Manufacturer, string Model, string SystemFamily, string Bios, string BiosDate);
public sealed record DynamicSystemMetrics(double CpuPercent, double RamUsedGB, double RamTotalGB, double SystemDriveFreeGB, double SystemDriveTotalGB, string LenovoServiceStatus);
public sealed record SystemSnapshot(float CpuPercent, double RamUsedGB, double RamTotalGB, double SystemDriveFreeGB, double SystemDriveTotalGB, double ChargeWatts, double DischargeWatts, double Voltage, string Manufacturer, string Model, string Bios, string LenovoServiceStatus);

public static class SystemTelemetry
{
    private static readonly object CpuLock = new();
    private static ulong _lastIdle;
    private static ulong _lastKernel;
    private static ulong _lastUser;
    private static bool _hasCpuSample;
    private static StaticSystemInfo? _staticCache;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
        public ulong ToUInt64() => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    public static StaticSystemInfo ReadStaticInfo()
    {
        if (_staticCache is not null) return _staticCache;

        string manufacturer = "";
        string model = "";
        string family = "";
        string bios = "Unavailable";
        string biosDate = "";

        using (var computer = new ManagementObjectSearcher("SELECT Manufacturer, Model, SystemFamily FROM Win32_ComputerSystem"))
        using (var rows = computer.Get())
        {
            var comp = rows.Cast<ManagementObject>().FirstOrDefault();
            if (comp is not null)
            {
                manufacturer = Convert.ToString(comp["Manufacturer"])?.Trim() ?? "";
                model = Convert.ToString(comp["Model"])?.Trim() ?? "";
                family = Convert.ToString(comp["SystemFamily"])?.Trim() ?? "";
            }
        }

        using (var biosQuery = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS"))
        using (var rows = biosQuery.Get())
        {
            var b = rows.Cast<ManagementObject>().FirstOrDefault();
            if (b is not null)
            {
                bios = Convert.ToString(b["SMBIOSBIOSVersion"])?.Trim() ?? "Unavailable";
                string rawDate = Convert.ToString(b["ReleaseDate"]) ?? "";
                biosDate = rawDate.Length >= 8 ? $"{rawDate[..4]}-{rawDate[4..6]}-{rawDate[6..8]}" : rawDate;
            }
        }

        _staticCache = new StaticSystemInfo(manufacturer, model, family, bios, biosDate);
        return _staticCache;
    }

    public static double ReadCpuPercent(bool allowShortSample = false)
    {
        lock (CpuLock)
        {
            if (!GetSystemTimes(out var idle, out var kernel, out var user)) return 0d;
            ulong i = idle.ToUInt64();
            ulong k = kernel.ToUInt64();
            ulong u = user.ToUInt64();

            if (!_hasCpuSample)
            {
                _lastIdle = i;
                _lastKernel = k;
                _lastUser = u;
                _hasCpuSample = true;
                if (!allowShortSample) return 0d;

                // Only used by one-shot CLI invocations that have no prior baseline sample.
                Thread.Sleep(60);
                if (!GetSystemTimes(out idle, out kernel, out user)) return 0d;
                i = idle.ToUInt64();
                k = kernel.ToUInt64();
                u = user.ToUInt64();
            }

            ulong idleDelta = i - _lastIdle;
            ulong totalDelta = (k - _lastKernel) + (u - _lastUser);
            _lastIdle = i;
            _lastKernel = k;
            _lastUser = u;

            if (totalDelta == 0) return 0d;
            double busy = (double)(totalDelta - Math.Min(idleDelta, totalDelta)) / totalDelta * 100d;
            return Math.Clamp(busy, 0d, 100d);
        }
    }

    public static (double UsedGB, double TotalGB) ReadMemoryGB()
    {
        var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref mem)) return (0d, 0d);
        double total = mem.TotalPhys / 1073741824d;
        double used = (mem.TotalPhys - mem.AvailPhys) / 1073741824d;
        return (used, total);
    }

    public static (double FreeGB, double TotalGB) ReadSystemDriveGB()
    {
        string drive = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System))!;
        var di = new DriveInfo(drive);
        return (di.AvailableFreeSpace / 1073741824d, di.TotalSize / 1073741824d);
    }

    public static string ReadLenovoServiceStatus()
    {
        try
        {
            using var service = new ServiceController("LenovoVantageService");
            return service.Status.ToString();
        }
        catch (InvalidOperationException)
        {
            return "Not installed";
        }
    }

    public static DynamicSystemMetrics ReadDynamic(bool includeServiceStatus = true, bool allowShortCpuSample = false)
    {
        double cpu = ReadCpuPercent(allowShortCpuSample);
        var (ramUsed, ramTotal) = ReadMemoryGB();
        var (driveFree, driveTotal) = ReadSystemDriveGB();
        string service = includeServiceStatus ? ReadLenovoServiceStatus() : "";
        return new DynamicSystemMetrics(cpu, ramUsed, ramTotal, driveFree, driveTotal, service);
    }

    // Preserved for CLI compatibility; avoids duplicate BatteryWmi calls when battery is supplied.
    public static SystemSnapshot Read(DetailedBatteryReading? existingBattery = null)
    {
        var dyn = ReadDynamic(includeServiceStatus: true, allowShortCpuSample: true);
        var info = ReadStaticInfo();
        var battery = existingBattery ?? BatteryWmi.ReadDetailed();
        return new SystemSnapshot(
            (float)dyn.CpuPercent,
            dyn.RamUsedGB,
            dyn.RamTotalGB,
            dyn.SystemDriveFreeGB,
            dyn.SystemDriveTotalGB,
            battery.ChargeRate / 1000d,
            battery.DischargeRate / 1000d,
            battery.Voltage / 1000d,
            info.Manufacturer,
            info.Model,
            info.Bios,
            dyn.LenovoServiceStatus);
    }
}
