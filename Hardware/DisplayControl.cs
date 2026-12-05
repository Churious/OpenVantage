using System.ComponentModel;
using System.Management;
using System.Runtime.InteropServices;

namespace OpenVantage.Hardware;

public sealed record DisplayModeSummary(int Width, int Height, int RefreshRate, int[] SupportedRates);
public sealed record BrightnessReading(int? Current, int[]? Levels);

public static class DisplayControl
{
    private static readonly object RatesLock = new();
    private static int[]? _cachedRates;
    private static (int W, int H) _cachedResolution;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public ushort SpecVersion, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public int PositionX, PositionY;
        public uint DisplayOrientation, DisplayFixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public ushort LogPixels;
        public uint BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency, ICMMethod, ICMIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string? device, int mode, ref DevMode settings);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string? device, ref DevMode settings, IntPtr hwnd, uint flags, IntPtr param);

    public static void InvalidateCache()
    {
        lock (RatesLock) _cachedRates = null;
    }

    public static DisplayModeSummary ReadDisplayMode()
    {
        var current = CurrentMode();
        if (current.DisplayFrequency == 0)
            throw new InvalidOperationException("Windows did not report the current refresh rate.");
        int w = checked((int)current.PelsWidth);
        int h = checked((int)current.PelsHeight);
        int[] rates = SupportedRefreshRatesFor(w, h);
        return new DisplayModeSummary(w, h, checked((int)current.DisplayFrequency), rates);
    }

    public static int CurrentRefreshRate() => ReadDisplayMode().RefreshRate;

    public static int[] SupportedRefreshRates()
    {
        var current = CurrentMode();
        return SupportedRefreshRatesFor(checked((int)current.PelsWidth), checked((int)current.PelsHeight));
    }

    private static int[] SupportedRefreshRatesFor(int width, int height)
    {
        lock (RatesLock)
        {
            if (_cachedRates is not null && _cachedResolution == (width, height))
                return _cachedRates;

            var rates = new SortedSet<int>();
            for (int index = 0; ; index++)
            {
                var mode = NewMode();
                if (!EnumDisplaySettings(null, index, ref mode)) break;
                if (mode.PelsWidth == width && mode.PelsHeight == height && mode.DisplayFrequency > 0)
                    rates.Add((int)mode.DisplayFrequency);
            }
            _cachedResolution = (width, height);
            _cachedRates = [.. rates];
            return _cachedRates;
        }
    }

    public static void SetRefreshRate(int hz)
    {
        var current = CurrentMode();
        int[] supported = SupportedRefreshRatesFor((int)current.PelsWidth, (int)current.PelsHeight);
        if (!supported.Contains(hz))
            throw new ArgumentOutOfRangeException(nameof(hz), "Refresh rate is not supported at the current resolution.");

        current.DisplayFrequency = (uint)hz;
        current.Fields |= 0x00400000;
        int result = ChangeDisplaySettingsEx(null, ref current, IntPtr.Zero, 0, IntPtr.Zero);
        if (result != 0)
            throw new InvalidOperationException($"Windows rejected the {hz} Hz display mode (code {result}).");
        int actual = CurrentRefreshRate();
        if (actual != hz) throw new InvalidOperationException($"Refresh-rate readback was {actual} Hz; expected {hz} Hz.");
    }

    private static DevMode NewMode() => new()
    {
        DeviceName = new string('\0', 32),
        FormName = new string('\0', 32),
        Size = (ushort)Marshal.SizeOf<DevMode>()
    };

    private static DevMode CurrentMode()
    {
        var mode = NewMode();
        if (!EnumDisplaySettings(null, -1, ref mode))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not read display mode.");
        return mode;
    }

    public static int? ReadBrightness()
    {
        return ReadBrightnessDetails().Current;
    }

    public static BrightnessReading ReadBrightnessDetails()
    {
        using var query = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness, Levels FROM WmiMonitorBrightness");
        using var rows = query.Get();
        if (rows.Cast<ManagementObject>().FirstOrDefault() is not { } row) return new(null, null);
        int current = Convert.ToInt32(row["CurrentBrightness"]);
        object? rawLevels = row["Levels"];
        int levelCount = rawLevels is null or Array ? 0 : Convert.ToInt32(rawLevels);
        // The target WMI provider reports 101 as a scalar count for its verified 0..100 level range.
        int[]? levels = rawLevels switch
        {
            Array raw => raw.Cast<object>().Select(Convert.ToInt32).Distinct().Order().ToArray(),
            not null when levelCount is > 0 and <= 101 => Enumerable.Range(0, levelCount).ToArray(),
            _ => null
        };
        return new(current, levels);
    }

    public static void SetBrightness(int value)
    {
        if (value is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(value));
        using var query = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
        using var rows = query.Get();
        var row = rows.Cast<ManagementObject>().FirstOrDefault()
            ?? throw new InvalidOperationException("Monitor brightness control is unavailable.");
        using var input = row.GetMethodParameters("WmiSetBrightness")
            ?? throw new InvalidOperationException("WmiSetBrightness parameters are unavailable.");
        input["Timeout"] = 1u;
        input["Brightness"] = (byte)value;
        using var output = row.InvokeMethod("WmiSetBrightness", input, null);
        uint? result = output is null || output["ReturnValue"] is null ? null : Convert.ToUInt32(output["ReturnValue"]);
        if (result is > 0) throw new InvalidOperationException($"WmiSetBrightness failed with status {result}.");
        // The 21V0 provider may return no output object and update CurrentBrightness asynchronously.
        int? actual = null;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            actual = ReadBrightness();
            if (actual == value) return;
            Thread.Sleep(100);
        }
        throw new InvalidOperationException($"Brightness readback was {actual?.ToString() ?? "unavailable"}%; expected {value}% after 2 seconds.");
    }
}
