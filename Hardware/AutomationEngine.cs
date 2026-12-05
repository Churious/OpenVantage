using Microsoft.Win32;
using System.Text.Json;
using System.IO;

namespace OpenVantage.Hardware;

public sealed record AutomationProfile(bool Enabled, int? RefreshRate, PowerMode? PowerMode, int? BacklightLevel, LenovoThermalMode? ThermalMode = null);
public sealed record AutomationSettings(AutomationProfile Ac, AutomationProfile Battery);

public sealed class AutomationEngine : IDisposable
{
    private static readonly string SettingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenVantage", "settings.json");
    public static AutomationSettings Settings { get; private set; } = Load();
    public event EventHandler<Exception>? ApplyFailed;
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    public AutomationEngine() => SystemEvents.PowerModeChanged += OnPowerModeChanged;
    private static AutomationSettings Load()
    {
        try { return File.Exists(SettingsPath) ? JsonSerializer.Deserialize<AutomationSettings>(File.ReadAllText(SettingsPath)) ?? Defaults : Defaults; }
        catch (JsonException) { return Defaults; }
    }
    private static AutomationSettings Defaults => new(new(false, null, null, null), new(false, null, null, null));
    public static void Save(AutomationSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!); File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true })); Settings = settings;
    }
    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        _ = ApplyForCurrentPowerSourceAsync();
    }

    private async Task ApplyForCurrentPowerSourceAsync()
    {
        if (!await _applyGate.WaitAsync(0)) return;
        try
        {
            await Task.Run(() =>
            {
                bool ac = BatteryWmi.Read().PowerOnline;
                var profile = ac ? Settings.Ac : Settings.Battery;
                if (!profile.Enabled) return;
                if (profile.RefreshRate is int hz) DisplayControl.SetRefreshRate(hz);
                if (profile.PowerMode is PowerMode mode) PowerModeControl.Set(mode);
                if (profile.BacklightLevel is int level) EnergyDrv.SetBacklightLevel(level);
                if (profile.ThermalMode is LenovoThermalMode thermal && HardwareVerificationService.IsVerified("thermal"))
                    ThermalModeControl.Set(thermal);
            });
        }
        catch (Exception ex) { ApplyFailed?.Invoke(this, ex); }
        finally { _applyGate.Release(); }
    }
    public void Dispose() => SystemEvents.PowerModeChanged -= OnPowerModeChanged;
}
