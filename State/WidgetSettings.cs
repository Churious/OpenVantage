using System.Text.Json;
using System.IO;
using Microsoft.Win32;

namespace OpenVantage.State;

public enum OverlayLayout { Horizontal, Vertical, Compact }
public enum OverlayCornerSnap { None, TopLeft, TopRight, BottomLeft, BottomRight }
public enum WidgetThemeMode { System, Light, Dark }
public enum WidgetRefreshPolicy { Balanced, PowerSaver, Responsive }
public enum WidgetMetricKind { BatteryPercent, BatteryPower, BatteryEta, CpuUsage, RamUsage, RefreshRate, ThermalMode }
public enum AppLanguage { System, English, Korean, Japanese, ChineseSimplified, ChineseTraditional, German, Spanish }

public sealed record WidgetSettingsData
{
    public int SchemaVersion { get; init; } = 1;
    public AppLanguage Language { get; init; } = AppLanguage.System;
    public bool DesktopOverlayEnabled { get; init; }
    public bool TaskbarMonitorEnabled { get; init; }
    public bool TrayIconShowsBatteryPercent { get; init; } = true;
    public OverlayLayout OverlayLayout { get; init; } = OverlayLayout.Horizontal;
    public List<WidgetMetricKind> OverlayMetrics { get; init; } = [WidgetMetricKind.BatteryPercent, WidgetMetricKind.BatteryPower, WidgetMetricKind.CpuUsage, WidgetMetricKind.RamUsage];
    public List<WidgetMetricKind> TaskbarMetrics { get; init; } = [WidgetMetricKind.BatteryPercent, WidgetMetricKind.BatteryPower, WidgetMetricKind.CpuUsage, WidgetMetricKind.RamUsage];
    public double OverlayScale { get; init; } = 1.0;
    public double OverlayOpacity { get; init; } = 0.92;
    public double OverlayCornerRadius { get; init; } = 16.0;
    public WidgetThemeMode ThemeMode { get; init; } = WidgetThemeMode.System;
    public string PreferredMonitorDevice { get; init; } = "";
    public double? OverlayLeft { get; init; }
    public double? OverlayTop { get; init; }
    public bool OverlayTopmost { get; init; } = true;
    public bool OverlayClickThrough { get; init; }
    public bool OverlayLockPosition { get; init; }
    public bool OverlayAutoHideFullscreen { get; init; } = true;
    public bool OverlaySnapToEdges { get; init; } = true;
    public OverlayCornerSnap OverlayCornerSnap { get; init; } = OverlayCornerSnap.None;
    public bool QuickPanelPinned { get; init; }
    public WidgetRefreshPolicy RefreshPolicy { get; init; } = WidgetRefreshPolicy.Balanced;
    public static WidgetSettingsData Defaults => new();

    public WidgetSettingsData Normalize() => this with
    {
        SchemaVersion = 1,
        Language = Enum.IsDefined(Language) ? Language : AppLanguage.System,
        OverlayScale = double.IsFinite(OverlayScale) ? Math.Clamp(OverlayScale, .85, 1.35) : 1,
        OverlayOpacity = double.IsFinite(OverlayOpacity) ? Math.Clamp(OverlayOpacity, 0.0, 1.0) : .92,
        OverlayCornerRadius = double.IsFinite(OverlayCornerRadius) ? Math.Clamp(Math.Round(OverlayCornerRadius), 0.0, 24.0) : 16.0,
        OverlayCornerSnap = Enum.IsDefined(OverlayCornerSnap) ? OverlayCornerSnap : OverlayCornerSnap.None,
        OverlayLeft = double.IsFinite(OverlayLeft ?? 0) ? OverlayLeft : null,
        OverlayTop = double.IsFinite(OverlayTop ?? 0) ? OverlayTop : null,
        PreferredMonitorDevice = PreferredMonitorDevice ?? "",
        OverlayMetrics = NormalizeMetrics(OverlayMetrics), TaskbarMetrics = NormalizeMetrics(TaskbarMetrics)
    };
    private static List<WidgetMetricKind> NormalizeMetrics(List<WidgetMetricKind>? values) => values?.Where(Enum.IsDefined).Distinct().ToList() ?? [];
}

public sealed class WidgetSettingsStore
{
    private const string RegistryPath = @"Software\OpenVantage";
    private readonly string _path;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public event EventHandler<WidgetSettingsData>? Changed;
    public WidgetSettingsStore(string? path = null) => _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenVantage", "widgets.json");

    public WidgetSettingsData Load()
    {
        if (!File.Exists(_path))
        {
            WidgetSettingsData migrated = MigrateLegacy().Normalize();
            try { Save(migrated); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { AppLogger.Default.Warning("WidgetSettings", "Could not persist migrated widget settings.", ex); }
            return migrated;
        }
        try { return (JsonSerializer.Deserialize<WidgetSettingsData>(File.ReadAllText(_path), JsonOptions) ?? WidgetSettingsData.Defaults).Normalize(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { AppLogger.Default.Warning("WidgetSettings", "Could not load widget settings; defaults will be used.", ex); return WidgetSettingsData.Defaults.Normalize(); }
    }

    public void Save(WidgetSettingsData settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        WidgetSettingsData normalized = settings.Normalize();
        string? directory = Path.GetDirectoryName(_path);
        string temp = _path + ".tmp";
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(temp, JsonSerializer.Serialize(normalized, JsonOptions));
        if (File.Exists(_path)) File.Replace(temp, _path, null); else File.Move(temp, _path);
        Changed?.Invoke(this, normalized);
    }

    public WidgetSettingsData ResetToDefaults() { var value = WidgetSettingsData.Defaults.Normalize(); Save(value); return value; }

    public static TimeSpan GetRefreshInterval(WidgetRefreshPolicy policy, bool onBattery, bool hasActiveUi)
    {
        if (!hasActiveUi) return TimeSpan.FromSeconds(60);
        int seconds = policy switch
        {
            WidgetRefreshPolicy.PowerSaver => onBattery ? 8 : 5,
            WidgetRefreshPolicy.Responsive => onBattery ? 4 : 2,
            _ => onBattery ? 5 : 3
        };
        return TimeSpan.FromSeconds(seconds);
    }

    private WidgetSettingsData MigrateLegacy()
    {
        var data = WidgetSettingsData.Defaults;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
            if (key is null) return data;
            return data with
            {
                DesktopOverlayEnabled = ReadBool(key, "DesktopWidgetEnabled", data.DesktopOverlayEnabled),
                OverlayTopmost = ReadBool(key, "DesktopWidgetTopmost", data.OverlayTopmost),
                OverlayLeft = ReadDouble(key, "DesktopWidgetLeft"), OverlayTop = ReadDouble(key, "DesktopWidgetTop"),
                TrayIconShowsBatteryPercent = ReadBool(key, "TrayIconShowsBatteryPercent", data.TrayIconShowsBatteryPercent)
            };
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or FormatException or InvalidCastException)
        { AppLogger.Default.Warning("WidgetSettings", "Could not migrate legacy widget settings.", ex); return data; }
    }
    private static bool ReadBool(RegistryKey key, string name, bool fallback) => key.GetValue(name) is object value ? Convert.ToInt32(value) != 0 : fallback;
    private static double? ReadDouble(RegistryKey key, string name) => key.GetValue(name) is object value && double.TryParse(value.ToString(), out double parsed) && double.IsFinite(parsed) ? parsed : null;
}
