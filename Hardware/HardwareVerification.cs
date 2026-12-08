using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Management;

namespace OpenVantage.Hardware;

public enum HardwareVerificationStatus { Ready, Pass, Fail, Inconclusive, Skipped, Unsupported }

public sealed record HardwareVerificationRead(bool Supported, long Value, string Display, string Guard = "", string? BlockReason = null, IReadOnlyList<long>? Alternatives = null);
public sealed record HardwareVerificationPlan(string Feature, HardwareVerificationStatus Status, long Original, long Requested, string CurrentDisplay, string RequestedDisplay, string Message, string Guard = "");
public sealed record HardwareVerificationResult(string Feature, HardwareVerificationStatus Status, string Original, string Requested, string Observed, string Restored, string Message, DateTimeOffset Timestamp, string Bios = "");

public sealed record HardwareVerificationAdapter(
    Func<HardwareVerificationRead> Read,
    Func<long, IReadOnlyList<long>?, (long Value, string Display)> ChooseChange,
    Action<long> Write,
    Func<long, string> Format);

public sealed class HardwareVerificationReadException(string message, Exception innerException) : Exception(message, innerException);

public sealed class HardwareVerificationService
{
    private readonly IReadOnlyDictionary<string, HardwareVerificationAdapter> _adapters;
    private readonly string _logPath;
    private readonly bool _validateTarget;
    private string _biosVersion = "";
    private static readonly JsonSerializerOptions LogOptions = new() { Converters = { new JsonStringEnumConverter() } };

    public HardwareVerificationService(string? logPath = null, IReadOnlyDictionary<string, HardwareVerificationAdapter>? adapters = null)
    {
        _logPath = logPath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenVantage", "hardware-verification.jsonl");
        _validateTarget = adapters is null;
        _adapters = adapters ?? CreateAdapters();
    }

    public static string[] Features => ["rapid", "nightcharge", "backlight", "kbla", "kblr", "power", "refresh", "brightness", "fnlock", "usb", "thermal"];

    public static bool IsVerified(string feature)
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenVantage", "hardware-verification.jsonl");
        if (!File.Exists(path)) return false;
        string? latestStatus = null;
        foreach (string line in File.ReadLines(path))
        {
            using var row = JsonDocument.Parse(line);
            if (row.RootElement.TryGetProperty("Feature", out var name)
                && string.Equals(name.GetString(), feature, StringComparison.OrdinalIgnoreCase)
                && row.RootElement.TryGetProperty("Status", out var status))
            {
                latestStatus = status.ValueKind == JsonValueKind.String ? status.GetString() : null;
            }
        }
        return string.Equals(latestStatus, "Pass", StringComparison.OrdinalIgnoreCase);
    }

    public HardwareVerificationPlan Prepare(string feature)
    {
        if (!_adapters.TryGetValue(feature, out var adapter))
            return new(feature, HardwareVerificationStatus.Unsupported, 0, 0, "", "", "Unknown verification feature.");
        try
        {
            if (_validateTarget) _biosVersion = ValidateHardwarePreconditions();
            HardwareVerificationRead current = adapter.Read();
            if (!current.Supported)
                return new(feature, HardwareVerificationStatus.Unsupported, current.Value, current.Value, current.Display, "", "Feature is not supported by the current hardware.");
            var (requested, requestedDisplay) = adapter.ChooseChange(current.Value, current.Alternatives);
            if (!string.IsNullOrWhiteSpace(current.BlockReason))
            {
                HardwareVerificationStatus blockedStatus = feature.Equals("rapid", StringComparison.OrdinalIgnoreCase)
                    && (current.BlockReason.Contains("AC power is not connected", StringComparison.OrdinalIgnoreCase)
                        || current.BlockReason.Contains("Conservation Mode is enabled", StringComparison.OrdinalIgnoreCase))
                    ? HardwareVerificationStatus.Skipped
                    : HardwareVerificationStatus.Inconclusive;
                return new(feature, blockedStatus, current.Value, requested, current.Display, requestedDisplay, current.BlockReason, current.Guard);
            }
            if (requested == current.Value)
                return new(feature, HardwareVerificationStatus.Skipped, current.Value, requested, current.Display, requestedDisplay, "No supported alternate setting is available.", current.Guard);
            return new(feature, HardwareVerificationStatus.Ready, current.Value, requested, current.Display, requestedDisplay, $"Ready; original={current.Display}; requested={requestedDisplay}; no write has been performed.", current.Guard);
        }
        catch (Exception ex)
        {
            return new(feature, HardwareVerificationStatus.Inconclusive, 0, 0, "Unreadable", "", ex.Message);
        }
    }

    public async Task<HardwareVerificationResult> ExecuteAsync(HardwareVerificationPlan plan, bool approved, CancellationToken cancellationToken = default)
    {
        if (!_adapters.TryGetValue(plan.Feature, out var adapter))
            return await RecordAsync(Result(plan, HardwareVerificationStatus.Unsupported, "", "", "Unknown verification feature.")).ConfigureAwait(false);
        if (plan.Status == HardwareVerificationStatus.Unsupported)
            return await RecordAsync(Result(plan, HardwareVerificationStatus.Unsupported, plan.CurrentDisplay, "", plan.Message)).ConfigureAwait(false);
        if (plan.Status == HardwareVerificationStatus.Inconclusive)
            return await RecordAsync(Result(plan, HardwareVerificationStatus.Inconclusive, "", "", plan.Message)).ConfigureAwait(false);
        if (plan.Status == HardwareVerificationStatus.Skipped)
            return await RecordAsync(Result(plan, HardwareVerificationStatus.Skipped, plan.CurrentDisplay, plan.CurrentDisplay, plan.Message)).ConfigureAwait(false);
        if (!approved)
            return await RecordAsync(Result(plan, HardwareVerificationStatus.Skipped, plan.CurrentDisplay, plan.CurrentDisplay, "User approval was not granted.")).ConfigureAwait(false);

        bool writeAttempted = false;
        string observed = "Not read";
        string restored = "Not attempted";
        bool requestedMatched = false;
        string message = "";
        HardwareVerificationStatus status = HardwareVerificationStatus.Fail;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_validateTarget)
            {
                try { _biosVersion = ValidateHardwarePreconditions(); }
                catch (Exception ex) { throw new HardwareVerificationReadException("Hardware verification preconditions failed; no write was performed.", ex); }
            }
            var before = adapter.Read();
            if (!before.Supported)
            {
                status = HardwareVerificationStatus.Unsupported;
                message = "Feature became unsupported before the write.";
                return await RecordAsync(Result(plan, status, before.Display, before.Display, message)).ConfigureAwait(false);
            }
            if (!string.IsNullOrWhiteSpace(before.BlockReason))
            {
                status = HardwareVerificationStatus.Inconclusive;
                message = $"Pre-write safety check failed: {before.BlockReason}";
                return await RecordAsync(Result(plan, status, before.Display, before.Display, message)).ConfigureAwait(false);
            }
            if (before.Value != plan.Original || before.Guard != plan.Guard)
            {
                status = HardwareVerificationStatus.Skipped;
                message = "State changed after preparation; no write was performed.";
                return await RecordAsync(Result(plan, status, before.Display, before.Display, message)).ConfigureAwait(false);
            }

            writeAttempted = true;
            Task writeTask = Task.Run(() => adapter.Write(plan.Requested), cancellationToken);
            if (await Task.WhenAny(writeTask, Task.Delay(TimeSpan.FromSeconds(8), cancellationToken)).ConfigureAwait(false) != writeTask)
            {
                message = "Write exceeded the 8 second response target; waiting for the synchronous driver call to finish before restoring.";
                try { await writeTask.ConfigureAwait(false); }
                catch (Exception ex) { message += $" Write failed: {ex.Message}"; throw new InvalidOperationException(message, ex); }
                throw new TimeoutException(message);
            }
            await writeTask.ConfigureAwait(false);
            HardwareVerificationRead after;
            try { after = adapter.Read(); }
            catch (Exception ex) { throw new HardwareVerificationReadException("Could not read hardware state after the write.", ex); }
            observed = after.Display;
            requestedMatched = after.Supported && after.Value == plan.Requested && after.Guard == plan.Guard && string.IsNullOrWhiteSpace(after.BlockReason);
            if (!requestedMatched) message = "Write returned, but readback did not match the requested state.";
            else status = HardwareVerificationStatus.Pass;
        }
        catch (TimeoutException ex)
        {
            message = $"Write timed out: {ex.Message}";
        }
        catch (HardwareVerificationReadException ex)
        {
            status = HardwareVerificationStatus.Inconclusive;
            message = ex.Message + " " + ex.InnerException?.Message;
        }
        catch (OperationCanceledException ex)
        {
            message = $"Verification was cancelled: {ex.Message}";
        }
        catch (Exception ex)
        {
            message = $"Write or readback failed: {ex.Message}";
            if (writeAttempted && observed == "Not read")
            {
                try
                {
                    var afterFailure = adapter.Read();
                    observed = afterFailure.Display;
                    if (!afterFailure.Supported || afterFailure.Guard != plan.Guard || !string.IsNullOrWhiteSpace(afterFailure.BlockReason))
                    {
                        status = HardwareVerificationStatus.Inconclusive;
                        message += " Post-failure state could not be confirmed as supported and safe.";
                    }
                }
                catch (Exception readException)
                {
                    status = HardwareVerificationStatus.Inconclusive;
                    observed = "Readback failed";
                    message += $" Post-failure readback failed: {readException.Message}";
                }
            }
        }
        finally
        {
            if (writeAttempted)
            {
                try
                {
                    await Task.Run(() => adapter.Write(plan.Original)).WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false);
                    var check = adapter.Read();
                    restored = check.Display;
                    if (!check.Supported || check.Value != plan.Original || check.Guard != plan.Guard)
                    {
                        status = HardwareVerificationStatus.Fail;
                        message = $"CRITICAL: original setting restoration failed. Readback: {check.Display}; expected {plan.CurrentDisplay}. {message}".Trim();
                    }
                    else if (!requestedMatched && status != HardwareVerificationStatus.Inconclusive)
                    {
                        status = HardwareVerificationStatus.Fail;
                    }
                }
                catch (Exception ex)
                {
                    status = HardwareVerificationStatus.Fail;
                    restored = "Readback failed";
                    message = $"CRITICAL: could not restore original setting: {ex.Message}. {message}".Trim();
                }
            }
        }

        return await RecordAsync(new(plan.Feature, status, plan.CurrentDisplay, plan.RequestedDisplay, observed, restored, message, DateTimeOffset.Now)).ConfigureAwait(false);
    }

    private async Task<HardwareVerificationResult> RecordAsync(HardwareVerificationResult result)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
            await File.AppendAllTextAsync(_logPath, JsonSerializer.Serialize(result, LogOptions) + Environment.NewLine).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result = result with { Status = HardwareVerificationStatus.Fail, Message = $"{result.Message} Verification log write failed: {ex.Message}".Trim() };
        }
        return result;
    }

    private HardwareVerificationResult Result(HardwareVerificationPlan plan, HardwareVerificationStatus status, string observed, string restored, string message) =>
        new(plan.Feature, status, plan.CurrentDisplay, plan.RequestedDisplay, observed, restored, message, DateTimeOffset.Now, _biosVersion);

    private static IReadOnlyDictionary<string, HardwareVerificationAdapter> CreateAdapters()
    {
        var adapters = new Dictionary<string, HardwareVerificationAdapter>(StringComparer.OrdinalIgnoreCase)
        {
            ["rapid"] = new(
                ReadRapidCharge,
                (value, _) => { long next = value == 0 ? 1 : 0; return (next, next == 1 ? "On" : "Off"); },
                value => EnergyDrv.SetRapidCharge(value != 0),
                value => value != 0 ? "On" : "Off"),
            ["backlight"] = new(
                () => { uint cap = EnergyDrv.ReadKeyboardBacklightCapability(); uint raw = EnergyDrv.ReadKeyboardBacklightState(); bool supported = (cap & 1) != 0 && (raw & 1) != 0; long level = (raw >> 1) & 3; long[] levels = Enumerable.Range(0, checked((int)(cap >> 1)) + 1).Select(x => (long)x).ToArray(); return new(supported, level, $"{BacklightName(level)} (state 0x{raw:X8}, cap 0x{cap:X8})", Alternatives: levels); },
                (value, levels) => SelectNearestAlternate(value, levels, BacklightName),
                value => EnergyDrv.SetBacklightLevel(checked((int)value)),
                value => BacklightName(value)),
            ["power"] = new(
                () => { PowerMode mode = PowerModeControl.Get(); return new(true, (long)mode, mode.ToString()); },
                (value, _) => { long next = value == (long)PowerMode.Balanced ? (long)PowerMode.Performance : value == (long)PowerMode.Performance ? (long)PowerMode.Battery : (long)PowerMode.Balanced; return (next, ((PowerMode)next).ToString()); },
                value => PowerModeControl.Set((PowerMode)value),
                value => ((PowerMode)value).ToString()),
            ["refresh"] = new(
                () => { var mode = DisplayControl.ReadDisplayMode(); long[] rates = mode.SupportedRates.Select(x => (long)x).ToArray(); return new(rates.Length > 0, mode.RefreshRate, $"{mode.RefreshRate} Hz ({mode.Width}x{mode.Height})", $"{mode.Width}x{mode.Height}", Alternatives: rates); },
                (value, rates) => SelectNearestAlternate(value, rates, x => $"{x} Hz"),
                value => DisplayControl.SetRefreshRate(checked((int)value)),
                value => $"{value} Hz"),
            ["brightness"] = new(
                () => { var reading = DisplayControl.ReadBrightnessDetails(); var levels = reading.Levels?.Select(x => (long)x).ToArray(); return new(reading.Current is not null, reading.Current ?? 0, reading.Current is null ? "Unavailable" : $"{reading.Current}%", BlockReason: levels is null ? "Monitor did not report supported brightness levels." : null, Alternatives: levels); },
                SelectBrightnessTarget,
                value => DisplayControl.SetBrightness(checked((int)value)),
                value => $"{value}%"),
            ["fnlock"] = new(
                () => { var state = EnergyDrv.ReadFnLock(); return new(state.Supported, state.Enabled ? 1 : 0, $"{(state.Enabled ? "On" : "Off")} (raw 0x{state.Raw:X8})", state.Supported ? "supported" : "unsupported"); },
                (value, _) => (value == 0 ? 1 : 0, value == 0 ? "On" : "Off"),
                value => EnergyDrv.SetFnLock(value != 0),
                value => value != 0 ? "On" : "Off"),
            ["usb"] = new(
                () => { var state = EnergyDrv.ReadAlwaysOnUsb(); return new(state.Supported, state.Enabled ? 1 : 0, $"{(state.Enabled ? "Enabled" : "Disabled")} (raw 0x{state.Raw:X8})", state.Supported ? "supported" : "unsupported"); },
                (value, _) => (value == 0 ? 1 : 0, value == 0 ? "Enabled" : "Disabled"),
                value => EnergyDrv.SetAlwaysOnUsb(value != 0),
                value => value != 0 ? "Enabled" : "Disabled"),
            ["thermal"] = new(
                () => { var reading = ThermalModeControl.Read(); long value = reading.Mode is null ? reading.RawSetting : (long)reading.Mode.Value; return new(reading.Supported && reading.Mode is not null, value, $"{reading.Mode?.ToString() ?? "Unknown"} (raw {reading.RawSetting}; capability 0x{reading.Capability:X}; dispatcher 0x{reading.DispatcherVersion:X})", "thermal", reading.Error, [1, 2, 3]); },
                (value, _) => SelectNearestAlternate(value, [1, 2, 3], x => ((LenovoThermalMode)x).ToString()),
                value => ThermalModeControl.Set((LenovoThermalMode)value),
                value => ((LenovoThermalMode)value).ToString()),
            ["nightcharge"] = new(
                () => { var state = EnergyDrv.ReadNightCharge(); bool conservation = EnergyDrv.ConservationEnabled; string? block = conservation ? "Conservation Mode is enabled; Night Charge is mutually exclusive." : null; return new(state.Supported, state.Enabled ? 1 : 0, $"{(state.Enabled ? "On" : "Off")} (cap 0x{state.RawCapability:X8}, state 0x{state.RawState:X8})", $"Conservation={conservation}", block); },
                (value, _) => (value == 0 ? 1 : 0, value == 0 ? "On" : "Off"),
                value => EnergyDrv.SetNightCharge(value != 0),
                value => value != 0 ? "On" : "Off"),
            ["kbla"] = new(
                () => { var state = EnergyDrv.ReadBacklightAutoDim(); return new(state.Supported, state.Enabled ? 1 : 0, $"{(state.Enabled ? "On" : "Off")} (cap 0x{state.RawCapability:X8}, state 0x{state.RawState:X8})", state.Supported ? "supported" : "unsupported"); },
                (value, _) => (value == 0 ? 1 : 0, value == 0 ? "On" : "Off"),
                value => EnergyDrv.SetBacklightAutoDim(value != 0),
                value => value != 0 ? "On" : "Off"),
            ["kblr"] = new(
                () => { var state = EnergyDrv.ReadBacklightReserve(); return new(state.Supported, state.Enabled ? 1 : 0, $"{(state.Enabled ? "On" : "Off")} (cap 0x{state.RawCapability:X8}, state 0x{state.RawState:X8})", state.Supported ? "supported" : "unsupported"); },
                (value, _) => (value == 0 ? 1 : 0, value == 0 ? "On" : "Off"),
                value => EnergyDrv.SetBacklightReserve(value != 0),
                value => value != 0 ? "On" : "Off")
        };
        return adapters;
    }

    private static HardwareVerificationRead ReadRapidCharge()
    {
        uint raw = EnergyDrv.ReadBatteryMode();
        bool capable = (raw & 0x00020000) != 0;
        bool enabled = (raw & EnergyDrv.RapidChargeBit) != 0;
        bool conservation = (raw & EnergyDrv.ConservationBit) != 0;
        bool ac = BatteryWmi.ReadDetailed().PowerOnline;
        string display = $"{(enabled ? "On" : "Off")} (GBMD 0x{raw:X8}; Conservation={(conservation ? "On" : "Off")}; AC={(ac ? "Connected" : "Battery")})";
        string? block = conservation ? "Conservation Mode is enabled; Rapid Charge test is blocked by conflicting charge policy." : !ac ? "AC power is not connected; Rapid Charge test requires AC power." : null;
        return new(capable, enabled ? 1 : 0, display, $"AC={ac};Conservation={conservation}", block);
    }

    public static (long Value, string Display) SelectBrightnessTarget(long current, IReadOnlyList<long>? levels)
    {
        if (current is < 0 or > 100 || levels is null) return (current, "No supported alternate brightness");
        long? next = levels.Where(x => x is >= 0 and <= 100 && x != current && Math.Abs(x - current) is >= 1 and <= 5)
            .OrderBy(x => Math.Abs(x - current)).ThenBy(x => x).Cast<long?>().FirstOrDefault();
        return next is null ? (current, "No supported alternate brightness") : (next.Value, $"{next.Value}%");
    }

    public static (long Value, string Display) SelectNearestAlternate(long current, IReadOnlyList<long>? values, Func<long, string> format)
    {
        long? next = values?.Where(x => x != current).OrderBy(x => Math.Abs(x - current)).ThenBy(x => x).Cast<long?>().FirstOrDefault();
        return next is null ? (current, "No supported alternate setting") : (next.Value, format(next.Value));
    }

    private static string BacklightName(long level) => level switch { 0 => "Off", 1 => "Low", 2 => "High", _ => $"Unknown ({level})" };

    public static bool IsTargetIdentity(string manufacturer, string model, string bios) =>
        manufacturer.Contains("LENOVO", StringComparison.OrdinalIgnoreCase)
        && model.Equals("21V0", StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrWhiteSpace(bios);

    private static string ValidateHardwarePreconditions()
    {
        using var systemQuery = new ManagementObjectSearcher("SELECT Manufacturer, Model FROM Win32_ComputerSystem");
        using var systemRows = systemQuery.Get();
        using var biosQuery = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion FROM Win32_BIOS");
        using var biosRows = biosQuery.Get();
        var system = systemRows.Cast<ManagementObject>().FirstOrDefault() ?? throw new InvalidOperationException("Computer identity is unavailable.");
        var bios = biosRows.Cast<ManagementObject>().FirstOrDefault() ?? throw new InvalidOperationException("BIOS identity is unavailable.");
        string manufacturer = Convert.ToString(system["Manufacturer"]) ?? "";
        string model = Convert.ToString(system["Model"]) ?? "";
        string version = Convert.ToString(bios["SMBIOSBIOSVersion"]) ?? "";
        if (!IsTargetIdentity(manufacturer, model, version))
            throw new InvalidOperationException($"Hardware verification requires LENOVO 21V0 with a reported BIOS version; found {manufacturer} {model} / {version}.");
        var automation = AutomationEngine.Settings;
        if (automation.Ac.Enabled || automation.Battery.Enabled)
            throw new InvalidOperationException("AC/Battery automation is enabled.");
        return version;
    }
}
