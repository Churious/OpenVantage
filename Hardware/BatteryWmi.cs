using System.Management;
using OpenVantage.State;

namespace OpenVantage.Hardware;

public sealed record BatteryReading(double Percentage, bool PowerOnline, bool Charging, uint Cycles, uint FullCapacityMWh);
public sealed record DetailedBatteryReading(double Percentage, bool PowerOnline, bool Charging, uint Cycles, uint FullCapacityMWh, uint Voltage, uint ChargeRate, uint DischargeRate, uint? DesignCapacityMWh, uint? RemainingCapacityMWh = null, bool Discharging = false);
public sealed record BatteryStaticInfo(string? Manufacturer, string? DeviceName, uint? DesignedCapacityMWh, string? Chemistry, bool IsRelativeCapacity);

public static class BatteryWmi
{
    private static readonly object StaticGate = new();
    private static BatteryStaticInfo? _staticInfo;
    private static int _cacheGeneration;
    public static void InvalidateStaticCache()
    {
        Interlocked.Increment(ref _cacheGeneration);
        Volatile.Write(ref _staticInfo, null);
    }
    public static uint? ReadDesignCapacity() => ReadStaticInfo()?.DesignedCapacityMWh;
    public static BatteryStaticInfo? ReadStaticInfo()
    {
        lock (StaticGate)
        {
            if (_staticInfo is not null) return _staticInfo;
            int generation = Volatile.Read(ref _cacheGeneration);
            try
            {
                using var row = QueryActive("BatteryStaticData", "ManufactureName, DeviceName, DesignedCapacity, Capabilities, Chemistry");
                bool relative = (Convert.ToUInt32(row["Capabilities"]) & 0x40000000) != 0;
                uint? design = Valid(row["DesignedCapacity"]);
                var info = new BatteryStaticInfo(Convert.ToString(row["ManufactureName"]), Convert.ToString(row["DeviceName"]), relative ? null : design, DecodeChemistry(Valid(row["Chemistry"])), relative);
                if (generation == Volatile.Read(ref _cacheGeneration) && !string.IsNullOrWhiteSpace(info.Manufacturer) && !string.IsNullOrWhiteSpace(info.DeviceName) && design is > 0) _staticInfo = info;
                return info;
            }
            catch (Exception ex)
            {
                AppLogger.Default.Warning(nameof(BatteryWmi), "Battery static details unavailable; will retry.", ex);
                return null;
            }
        }
    }
    private static uint? Valid(object? value) => value is null ? null : Convert.ToUInt32(value) is uint n && n != uint.MaxValue ? n : null;
    private static string? DecodeChemistry(uint? value)
    {
        if (value is null) return null;
        byte[] bytes = BitConverter.GetBytes(value.Value);
        if (bytes.Any(b => b < 32 || b > 126)) return null;
        string text = System.Text.Encoding.ASCII.GetString(bytes).Trim();
        return text.Equals("Lion", StringComparison.OrdinalIgnoreCase) ? "Li-ion" : text;
    }
    private static ManagementObject QueryActive(string className, string properties)
    {
        try { return Query(className, properties, true); }
        catch (ManagementException ex) when (ex.ErrorCode is ManagementStatus.InvalidQuery or ManagementStatus.InvalidProperty or ManagementStatus.NotSupported)
        { return Query(className, properties, false); }
    }
    private static ManagementObject Query(string className, string properties, bool filter)
    {
        using var searcher = new ManagementObjectSearcher(@"root\WMI", $"SELECT {properties} FROM {className}" + (filter ? " WHERE Active = TRUE" : ""));
        searcher.Options.Timeout = TimeSpan.FromSeconds(5);
        using var rows = searcher.Get();
        var found = rows.Cast<ManagementObject>().ToArray();
        if (found.Length == 1) return found[0];
        foreach (var row in found) row.Dispose();
        throw new InvalidOperationException($"Expected one active {className} instance; found {found.Length}.");
    }
    public static BatteryReading Read()
    {
        var d = ReadDetailed();
        return new(d.Percentage, d.PowerOnline, d.Charging, d.Cycles, d.FullCapacityMWh);
    }
    public static DetailedBatteryReading ReadDetailed()
    {
        using var s = QueryActive("BatteryStatus", "RemainingCapacity, PowerOnline, Charging, Discharging, Voltage, ChargeRate, DischargeRate");
        using var f = QueryActive("BatteryFullChargedCapacity", "FullChargedCapacity");
        using var c = QueryActive("BatteryCycleCount", "CycleCount");
        uint full = Valid(f["FullChargedCapacity"]) ?? throw new InvalidOperationException("Battery capacity unavailable.");
        if (full == 0) throw new InvalidOperationException("Battery capacity is zero.");
        uint remaining = Valid(s["RemainingCapacity"]) ?? throw new InvalidOperationException("Battery remaining capacity unavailable.");
        // Legacy non-nullable fields cannot represent unknown telemetry: fail rather than fabricate zeroes.
        uint voltage = Valid(s["Voltage"]) ?? throw new InvalidOperationException("Battery voltage unavailable.");
        uint charge = Valid(s["ChargeRate"]) ?? throw new InvalidOperationException("Battery charge rate unavailable.");
        uint discharge = Valid(s["DischargeRate"]) ?? throw new InvalidOperationException("Battery discharge rate unavailable.");
        var info = ReadStaticInfo();
        return new(Math.Clamp(remaining / (double)full * 100, 0, 100), Convert.ToBoolean(s["PowerOnline"]), Convert.ToBoolean(s["Charging"]), Convert.ToUInt32(c["CycleCount"]), full, voltage, charge, discharge, info?.DesignedCapacityMWh, info?.IsRelativeCapacity == false ? remaining : null, Convert.ToBoolean(s["Discharging"]));
    }
}
