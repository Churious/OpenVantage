using OpenVantage.Hardware;
using OpenVantage.State;
using System.IO;
using System.Management;
using System.ServiceProcess;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace OpenVantage.Cli;

public sealed record StatusSnapshot(
    int SchemaVersion,
    bool Ok,
    DateTimeOffset GeneratedAtUtc,
    DeviceStatusInfo Device,
    BatteryStatusInfo Battery,
    PowerStatusInfo Power,
    DisplayStatusInfo Display,
    HardwareStatusInfo Hardware,
    SystemStatusInfo System,
    EventMonitorStatusInfo EventMonitor,
    IReadOnlyList<FeatureCapability> Capabilities,
    IReadOnlyList<StatusError> Errors);

public sealed record DeviceStatusInfo(
    string Manufacturer,
    string Model,
    string SystemFamily,
    string Bios,
    string BiosDate,
    bool IsVerifiedTarget);

public sealed record BatteryStatusInfo(
    bool Available,
    double? Percentage,
    bool? PowerOnline,
    bool? Charging,
    bool? Discharging,
    uint? Cycles,
    uint? RemainingCapacityMWh,
    uint? FullChargedCapacityMWh,
    uint? DesignCapacityMWh,
    double? HealthPercent,
    double? VoltageV,
    double? ChargeWatts,
    double? DischargeWatts,
    string? Manufacturer,
    string? DeviceName,
    string? Chemistry,
    bool? IsRelativeCapacity,
    bool TemperatureSupported,
    double? TemperatureC,
    bool AdapterRatedWattsSupported,
    double? AdapterRatedWatts);

public sealed record PowerStatusInfo(
    PowerMode? WindowsPowerMode,
    ThermalModeStatusInfo LenovoThermalMode,
    VerifiedToggleStatus ConservationMode,
    VerifiedToggleStatus RapidCharge,
    VerifiedToggleStatus? NightCharge = null);

public sealed record ThermalModeStatusInfo(
    bool Supported,
    LenovoThermalMode? Mode,
    int? RawSetting,
    string? Capability,
    string? DispatcherVersion,
    bool Verified,
    string? Error);

public sealed record VerifiedToggleStatus(bool Supported, bool? Enabled, bool Verified);

public sealed record DisplayStatusInfo(
    int? Width,
    int? Height,
    int? RefreshRateHz,
    int[] SupportedRefreshRatesHz,
    bool BrightnessSupported,
    int? BrightnessPercent);

public sealed record HardwareStatusInfo(
    KeyboardBacklightStatus KeyboardBacklight,
    VerifiedRawToggleStatus FnLock,
    VerifiedRawToggleStatus AlwaysOnUsb,
    TouchpadStatusInfo Touchpad,
    CameraStatusInfo Camera,
    EnergyDrvRawStatus? EnergyDrvRaw,
    VerifiedRawToggleStatus? KeyboardBacklightAutoDim = null,
    VerifiedRawToggleStatus? KeyboardBacklightReserve = null);

public sealed record KeyboardBacklightStatus(bool Supported, int? Level, string? RawCapability, string? RawState);
public sealed record VerifiedRawToggleStatus(bool Supported, bool? Enabled, bool Verified, string? Raw);
public sealed record TouchpadStatusInfo(bool Supported, bool? Enabled, string? Error, bool ReadOnly);
public sealed record CameraStatusInfo(string? StatusRaw, bool? Enabled, bool ReadOnly);

public sealed record EnergyDrvRawStatus(
    string Gbmd,
    string Touchpad,
    string Camera,
    string QuietMode,
    string BatteryAdapter,
    string BatteryModeInfo,
    string KblcCap,
    string KblcState,
    string Als);

public sealed record SystemStatusInfo(
    double? CpuPercent,
    double? RamUsedGB,
    double? RamTotalGB,
    double? SystemDriveFreeGB,
    double? SystemDriveTotalGB,
    string? LenovoVantageServiceStatus);

public sealed record EventMonitorStatusInfo(bool KernelEventSubscribed, string Mode, string Reason);
public sealed record StatusError(string Subsystem, string Message);

public static class CommandLine
{
    public const int StatusJsonSchemaVersion = 1;

    private const string EventMonitorFallbackReason =
        "EnergyDrv 0x831020D4 registration/clear contract is shared and non-isolated (see docs/research/energydrv-events.md); using OS power/display events + adaptive bounded polling.";

    private static readonly JsonSerializerOptions StatusJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static int Run(string[] args)
    {
        bool isJsonStatus = args.Length == 2
            && args[0].Equals("status", StringComparison.OrdinalIgnoreCase)
            && (args[1].Equals("--json", StringComparison.OrdinalIgnoreCase) || args[1].Equals("-j", StringComparison.OrdinalIgnoreCase));

        if (isJsonStatus)
        {
            try
            {
                StatusSnapshot snapshot = CollectStatusSnapshot();
                Console.WriteLine(SerializeStatusSnapshot(snapshot));
                return snapshot.Errors.Count == 0 ? 0 : 4;
            }
            catch (Exception ex)
            {
                Console.WriteLine(SerializeStatusSnapshot(BuildFatalErrorSnapshot(ex.Message)));
                return 1;
            }
        }

        try
        {
            if (args.Length == 2 && args[0].Equals("verify", StringComparison.OrdinalIgnoreCase) && args[1] is "--help" or "-h")
            {
                Console.WriteLine("Usage: OpenVantage.Cli.exe verify <feature> [--approved-this-run]");
                Console.WriteLine("Runs one approved test, checks readback, and restores the original state.");
                return 0;
            }
            if (args.Length == 1 && (args[0] is "--help" or "-h"))
            {
                Console.WriteLine("Commands: status [--json] | usb status|on|off | watch-e8 [seconds] | verify <feature> [--approved-this-run] | verify-sequence --approved-this-run | thermal status|intelligent|battery|performance | conservation on|off | rapid on|off | nightcharge status|on|off | fnlock status|on|off | touchpad status | power battery|balanced|performance | refresh <hz> | brightness <0-100> | backlight off|low|high | autodim status|on|off | kblreserve status|on|off");
                return 0;
            }
            if (args.Length == 1 && args[0].Equals("status", StringComparison.OrdinalIgnoreCase))
            {
                PrintStatus();
                return 0;
            }
            if (args.Length == 2 && args[0].Equals("verify", StringComparison.OrdinalIgnoreCase))
                return Verify(args[1]);
            if (args.Length == 3 && args[0].Equals("verify", StringComparison.OrdinalIgnoreCase) && args[2].Equals("--approved-this-run", StringComparison.OrdinalIgnoreCase))
                return VerifyApproved(args[1]);
            if ((args.Length == 1 || args.Length == 2) && args[0].Equals("watch-e8", StringComparison.OrdinalIgnoreCase))
                return WatchE8(args.Length == 1 ? 15 : int.Parse(args[1]));
            if (args.Length == 2 && args[0].Equals("verify-sequence", StringComparison.OrdinalIgnoreCase) && args[1].Equals("--approved-this-run", StringComparison.OrdinalIgnoreCase))
                return VerifyApprovedSequence();
            if (args.Length == 2
                && (args[0].Equals("conservation", StringComparison.OrdinalIgnoreCase) || args[0].Equals("rapid", StringComparison.OrdinalIgnoreCase))
                && args[1].ToLowerInvariant() is "on" or "off")
            {
                bool enabled = args[1].Equals("on", StringComparison.OrdinalIgnoreCase);
                uint state = args[0].ToLowerInvariant() switch
                {
                    "conservation" => EnergyDrv.SetConservation(enabled),
                    "rapid" => EnergyDrv.SetRapidCharge(enabled),
                    _ => throw new ArgumentException("Usage: conservation on|off or rapid on|off")
                };
                Console.WriteLine($"GBMD: 0x{state:X8}");
                return 0;
            }
            if (args.Length == 2 && args[0].Equals("power", StringComparison.OrdinalIgnoreCase))
            {
                var mode = args[1].ToLowerInvariant() switch
                {
                    "battery" => PowerMode.Battery,
                    "balanced" => PowerMode.Balanced,
                    "performance" => PowerMode.Performance,
                    _ => throw new ArgumentException("Usage: power battery|balanced|performance")
                };
                PowerModeControl.Set(mode);
                Console.WriteLine($"Power mode: {mode}");
                return 0;
            }
            if (args.Length == 2 && args[0].Equals("refresh", StringComparison.OrdinalIgnoreCase))
            {
                DisplayControl.SetRefreshRate(int.Parse(args[1]));
                return 0;
            }
            if (args.Length == 2 && args[0].Equals("brightness", StringComparison.OrdinalIgnoreCase))
            {
                DisplayControl.SetBrightness(int.Parse(args[1]));
                return 0;
            }
            if (args.Length == 2 && args[0].Equals("backlight", StringComparison.OrdinalIgnoreCase))
            {
                int level = args[1].ToLowerInvariant() switch
                {
                    "off" => 0,
                    "low" => 1,
                    "high" => 2,
                    _ => throw new ArgumentException("Usage: backlight off|low|high")
                };
                EnergyDrv.SetBacklightLevel(level);
                return 0;
            }
            if (args.Length == 2 && args[0].Equals("nightcharge", StringComparison.OrdinalIgnoreCase))
            {
                if (args[1].Equals("status", StringComparison.OrdinalIgnoreCase))
                {
                    NightChargeReading night = EnergyDrv.ReadNightCharge();
                    Console.WriteLine(night.Supported ? $"Night Charge: {(night.Enabled ? "On" : "Off")} (cap 0x{night.RawCapability:X8}, state 0x{night.RawState:X8})" : $"Night Charge: unsupported (cap 0x{night.RawCapability:X8})");
                    return night.Supported ? 0 : 3;
                }
                if (args[1].Equals("on", StringComparison.OrdinalIgnoreCase) || args[1].Equals("off", StringComparison.OrdinalIgnoreCase))
                {
                    NightChargeReading actual = EnergyDrv.SetNightCharge(args[1].Equals("on", StringComparison.OrdinalIgnoreCase));
                    Console.WriteLine($"Night Charge: {(actual.Enabled ? "On" : "Off")} (state 0x{actual.RawState:X8})");
                    return 0;
                }
                throw new ArgumentException("Usage: nightcharge status|on|off");
            }
            if (args.Length == 2 && args[0].Equals("autodim", StringComparison.OrdinalIgnoreCase))
            {
                if (args[1].Equals("status", StringComparison.OrdinalIgnoreCase))
                {
                    BacklightToggleReading reading = EnergyDrv.ReadBacklightAutoDim();
                    Console.WriteLine(reading.Supported ? $"Keyboard Backlight Auto-Dim: {(reading.Enabled ? "On" : "Off")} (state 0x{reading.RawState:X8})" : $"Keyboard Backlight Auto-Dim: unsupported (cap 0x{reading.RawCapability:X8})");
                    return reading.Supported ? 0 : 3;
                }
                if (args[1].Equals("on", StringComparison.OrdinalIgnoreCase) || args[1].Equals("off", StringComparison.OrdinalIgnoreCase))
                {
                    BacklightToggleReading actual = EnergyDrv.SetBacklightAutoDim(args[1].Equals("on", StringComparison.OrdinalIgnoreCase));
                    Console.WriteLine($"Keyboard Backlight Auto-Dim: {(actual.Enabled ? "On" : "Off")} (state 0x{actual.RawState:X8})");
                    return 0;
                }
                throw new ArgumentException("Usage: autodim status|on|off");
            }
            if (args.Length == 2 && args[0].Equals("kblreserve", StringComparison.OrdinalIgnoreCase))
            {
                if (args[1].Equals("status", StringComparison.OrdinalIgnoreCase))
                {
                    BacklightToggleReading reading = EnergyDrv.ReadBacklightReserve();
                    Console.WriteLine(reading.Supported ? $"Keyboard Backlight Reserve: {(reading.Enabled ? "On" : "Off")} (state 0x{reading.RawState:X8})" : $"Keyboard Backlight Reserve: unsupported (cap 0x{reading.RawCapability:X8})");
                    return reading.Supported ? 0 : 3;
                }
                if (args[1].Equals("on", StringComparison.OrdinalIgnoreCase) || args[1].Equals("off", StringComparison.OrdinalIgnoreCase))
                {
                    BacklightToggleReading actual = EnergyDrv.SetBacklightReserve(args[1].Equals("on", StringComparison.OrdinalIgnoreCase));
                    Console.WriteLine($"Keyboard Backlight Reserve: {(actual.Enabled ? "On" : "Off")} (state 0x{actual.RawState:X8})");
                    return 0;
                }
                throw new ArgumentException("Usage: kblreserve status|on|off");
            }
            if (args.Length == 2 && args[0].Equals("fnlock", StringComparison.OrdinalIgnoreCase))
            {
                if (args[1].Equals("status", StringComparison.OrdinalIgnoreCase))
                {
                    FnLockReading status = EnergyDrv.ReadFnLock();
                    Console.WriteLine(status.Supported ? $"Fn Lock: {(status.Enabled ? "On" : "Off")} (raw 0x{status.Raw:X8})" : $"Fn Lock: unsupported (raw 0x{status.Raw:X8})");
                    return status.Supported ? 0 : 3;
                }
                if (args[1].Equals("on", StringComparison.OrdinalIgnoreCase) || args[1].Equals("off", StringComparison.OrdinalIgnoreCase))
                {
                    ValidateTarget(ReadTargetIdentity());
                    if (!HardwareVerificationService.IsVerified("fnlock"))
                        throw new InvalidOperationException("Fn Lock control is gated until `verify fnlock` passes on this installation.");
                    FnLockReading actual = EnergyDrv.SetFnLock(args[1].Equals("on", StringComparison.OrdinalIgnoreCase));
                    Console.WriteLine($"Fn Lock: {(actual.Enabled ? "On" : "Off")} (raw 0x{actual.Raw:X8})");
                    return 0;
                }
                throw new ArgumentException("Usage: fnlock status|on|off");
            }
            if (args.Length == 2 && args[0].Equals("touchpad", StringComparison.OrdinalIgnoreCase))
            {
                if (args[1].Equals("status", StringComparison.OrdinalIgnoreCase))
                {
                    var state = TouchpadControl.Read();
                    Console.WriteLine(!state.Supported ? $"Touchpad: unsupported ({state.Error})" : $"Touchpad: {(state.Enabled == true ? "Enabled" : "Disabled")}");
                    return state.Supported ? 0 : 3;
                }
                throw new ArgumentException("Touchpad is read-only; usage: touchpad status");
            }
            if (args.Length == 2 && args[0].Equals("thermal", StringComparison.OrdinalIgnoreCase))
            {
                if (args[1].Equals("status", StringComparison.OrdinalIgnoreCase))
                {
                    var reading = ThermalModeControl.Read();
                    Console.WriteLine(reading.Supported ? $"Lenovo Thermal (ITS): {reading.Mode?.ToString() ?? "unknown"}; raw={reading.RawSetting}; capability=0x{reading.Capability:X}; dispatcher=0x{reading.DispatcherVersion:X}" : $"Lenovo Thermal (ITS): unsupported ({reading.Error})");
                    return reading.Supported ? 0 : 3;
                }
                LenovoThermalMode mode = args[1].ToLowerInvariant() switch
                {
                    "intelligent" => LenovoThermalMode.Intelligent,
                    "battery" => LenovoThermalMode.BatterySaving,
                    "performance" => LenovoThermalMode.ExtremePerformance,
                    _ => throw new ArgumentException("Usage: thermal status|intelligent|battery|performance")
                };
                ValidateTarget(ReadTargetIdentity());
                if (!HardwareVerificationService.IsVerified("thermal"))
                    throw new InvalidOperationException("Thermal mode control is gated until `verify thermal` passes on this installation.");
                var actual = ThermalModeControl.Set(mode);
                Console.WriteLine($"Lenovo Thermal (ITS): {actual.Mode}; raw={actual.RawSetting}; capability=0x{actual.Capability:X}; dispatcher=0x{actual.DispatcherVersion:X}");
                return 0;
            }
            if (args.Length == 2 && args[0].Equals("usb", StringComparison.OrdinalIgnoreCase))
            {
                if (args[1].Equals("status", StringComparison.OrdinalIgnoreCase))
                {
                    AlwaysOnUsbReading usb = EnergyDrv.ReadAlwaysOnUsb();
                    Console.WriteLine(usb.Supported ? $"Always-On USB: supported; {(usb.Enabled ? "Enabled" : "Disabled")} (raw 0x{usb.Raw:X8})" : $"Always-On USB: unsupported (raw 0x{usb.Raw:X8})");
                    return usb.Supported ? 0 : 3;
                }
                if (args[1].Equals("on", StringComparison.OrdinalIgnoreCase) || args[1].Equals("off", StringComparison.OrdinalIgnoreCase))
                {
                    ValidateTarget(ReadTargetIdentity());
                    if (!HardwareVerificationService.IsVerified("usb"))
                        throw new InvalidOperationException("Always-On USB control is gated until `verify usb` passes on this installation.");
                    AlwaysOnUsbReading actual = EnergyDrv.SetAlwaysOnUsb(args[1].Equals("on", StringComparison.OrdinalIgnoreCase));
                    Console.WriteLine($"Always-On USB: {(actual.Enabled ? "Enabled" : "Disabled")} (raw 0x{actual.Raw:X8})");
                    return 0;
                }
                throw new ArgumentException("Usage: usb status|on|off");
            }

            Console.Error.WriteLine("Usage: status [--json] | usb status|on|off | watch-e8 [seconds] | verify <feature> [--approved-this-run] | thermal status|intelligent|battery|performance | conservation on|off | rapid on|off | nightcharge status|on|off | fnlock status|on|off | touchpad status | power battery|balanced|performance | refresh <hz> | brightness <0-100> | backlight off|low|high | autodim status|on|off | kblreserve status|on|off");
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private sealed record TargetIdentity(string Manufacturer, string Model, string Bios, string BiosDate);
    private static int VerifyApprovedSequence()
    {
        Console.WriteLine("Hardware verification sequence: Brightness, Refresh Rate, Keyboard Backlight, Rapid Charge.");
        TargetIdentity identity;
        IReadOnlyDictionary<string, ServiceControllerStatus> services;
        try
        {
            identity = ReadTargetIdentity();
            ValidateTarget(identity);
            Console.WriteLine($"Target: {identity.Manufacturer} {identity.Model}; BIOS {identity.Bios} ({identity.BiosDate})");

            var automation = AutomationEngine.Settings;
            if (automation.Ac.Enabled || automation.Battery.Enabled)
                throw new InvalidOperationException("Automation is enabled; refusing to run a hardware verification sequence.");
            Console.WriteLine("Automation: disabled (no AC/Battery write rules active).");

            string[] guiProcesses = Process.GetProcessesByName("OpenVantage").Select(p => p.ProcessName).Distinct().ToArray();
            Console.WriteLine($"OpenVantage GUI processes: {(guiProcesses.Length == 0 ? "none" : string.Join(", ", guiProcesses))}; UI refresh is read-only.");
            services = ReadControlServices();
            Console.WriteLine("Lenovo services: " + string.Join(", ", services.Select(pair => $"{pair.Key}={pair.Value}")));
            Console.WriteLine("Service state is monitored between tests; Lenovo services are left running.");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Preflight failed; no writes attempted: {ex.Message}");
            return 3;
        }

        var verifier = new HardwareVerificationService();
        foreach (string feature in new[] { "brightness", "refresh", "backlight", "rapid" })
        {
            try
            {
                ValidateTarget(ReadTargetIdentity());
                var automation = AutomationEngine.Settings;
                if (automation.Ac.Enabled || automation.Battery.Enabled)
                    throw new InvalidOperationException("Automation became enabled during the sequence.");
                var currentServices = ReadControlServices();
                if (!ServicesEqual(services, currentServices))
                    throw new InvalidOperationException("Lenovo service state changed during verification.");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"{feature}: INCONCLUSIVE; sequence stopped before this test: {ex.Message}");
                return 1;
            }

            var plan = verifier.Prepare(feature);
            Console.WriteLine($"\nPlan {feature}: {plan.CurrentDisplay} -> {plan.RequestedDisplay} -> restore {plan.CurrentDisplay} [{plan.Status}]");
            if (plan.Status != HardwareVerificationStatus.Ready)
            {
                var loggedPlan = verifier.ExecuteAsync(plan, approved: false).GetAwaiter().GetResult();
                Console.WriteLine($"[{feature}] {loggedPlan.Status.ToString().ToUpperInvariant()} | before={loggedPlan.Original} | requested={loggedPlan.Requested} | no write");
                Console.WriteLine(loggedPlan.Message);
                Console.WriteLine($"Log: {HardwareVerificationServiceLogPath()}");
                if (loggedPlan.Status is HardwareVerificationStatus.Unsupported or HardwareVerificationStatus.Skipped)
                    continue;
                Console.Error.WriteLine($"Sequence stopped before {feature}; current state could not be safely prepared.");
                return 3;
            }

            var result = verifier.ExecuteAsync(plan, approved: true).GetAwaiter().GetResult();
            Console.WriteLine($"[{feature}] {result.Status.ToString().ToUpperInvariant()} | before={result.Original} | requested={result.Requested} | after={result.Observed} | restored={result.Restored}");
            if (!string.IsNullOrWhiteSpace(result.Message)) Console.WriteLine(result.Message);
            Console.WriteLine($"Log: {HardwareVerificationServiceLogPath()}");

            if (result.Status != HardwareVerificationStatus.Pass)
            {
                if (result.Status is HardwareVerificationStatus.Unsupported or HardwareVerificationStatus.Skipped)
                {
                    Console.WriteLine($"{feature} had no verified write; continuing to the next independently prepared feature.");
                    continue;
                }
                bool baselineConfirmed = string.Equals(result.Observed, result.Original, StringComparison.Ordinal)
                    && string.Equals(result.Restored, result.Original, StringComparison.Ordinal);
                bool stateUnchangedFailure = baselineConfirmed
                    && (result.Message.Contains("did not change", StringComparison.OrdinalIgnoreCase)
                        || result.Message.Contains("readback did not match", StringComparison.OrdinalIgnoreCase)
                        || result.Message.Contains("readback was", StringComparison.OrdinalIgnoreCase))
                    && !result.Message.Contains("IOCTL", StringComparison.OrdinalIgnoreCase)
                    && !result.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase);
                if (result.Status == HardwareVerificationStatus.Fail && stateUnchangedFailure)
                {
                    Console.WriteLine($"{feature} did not reach the requested state; original and restored states match. Continuing with the independent next feature.");
                    continue;
                }
                Console.Error.WriteLine($"Sequence stopped after {feature}; later writes were not run.");
                return result.Status == HardwareVerificationStatus.Inconclusive ? 3 : 1;
            }
        }
        Console.WriteLine("All planned features passed write, readback and restoration checks.");
        return 0;
    }

    private static TargetIdentity ReadTargetIdentity()
    {
        using var computerQuery = new ManagementObjectSearcher("SELECT Manufacturer, Model FROM Win32_ComputerSystem");
        using var computerRows = computerQuery.Get();
        using var biosQuery = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS");
        using var biosRows = biosQuery.Get();
        var computer = computerRows.Cast<ManagementObject>().FirstOrDefault() ?? throw new InvalidOperationException("Win32_ComputerSystem returned no instance.");
        var bios = biosRows.Cast<ManagementObject>().FirstOrDefault() ?? throw new InvalidOperationException("Win32_BIOS returned no instance.");
        return new(Convert.ToString(computer["Manufacturer"]) ?? "", Convert.ToString(computer["Model"]) ?? "", Convert.ToString(bios["SMBIOSBIOSVersion"]) ?? "", Convert.ToString(bios["ReleaseDate"]) ?? "");
    }

    private static void ValidateTarget(TargetIdentity identity)
    {
        if (!HardwareVerificationService.IsTargetIdentity(identity.Manufacturer, identity.Model, identity.Bios))
            throw new InvalidOperationException($"Target mismatch. Expected LENOVO 21V0 with a reported BIOS version; found {identity.Manufacturer} {identity.Model} / {identity.Bios}.");
    }

    private static IReadOnlyDictionary<string, ServiceControllerStatus> ReadControlServices()
    {
        var states = new Dictionary<string, ServiceControllerStatus>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in new[] { "LenovoProcessManagement", "LenovoVantageService", "ACPIVPC" })
        {
            using var service = new ServiceController(name);
            states[name] = service.Status;
        }
        return states;
    }

    private static bool ServicesEqual(IReadOnlyDictionary<string, ServiceControllerStatus> left, IReadOnlyDictionary<string, ServiceControllerStatus> right) =>
        left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var status) && status == pair.Value);

    private static int Verify(string feature)
    {
        if (!HardwareVerificationService.Features.Contains(feature, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Verify one feature per run: rapid|backlight|power|refresh|brightness.");

        ValidateTarget(ReadTargetIdentity());
        var verifier = new HardwareVerificationService();
        var plan = verifier.Prepare(feature);
        Console.WriteLine($"Feature: {plan.Feature}");
        Console.WriteLine($"Current state: {plan.CurrentDisplay}");
        Console.WriteLine($"Proposed temporary change: {plan.RequestedDisplay}");
        if (plan.Status != HardwareVerificationStatus.Ready)
        {
            Console.WriteLine($"Result: {plan.Status.ToString().ToUpperInvariant()} — {plan.Message}");
            var planResult = verifier.ExecuteAsync(plan, approved: false).GetAwaiter().GetResult();
            Console.WriteLine($"Log: {HardwareVerificationServiceLogPath()}");
            return planResult.Status is HardwareVerificationStatus.Unsupported or HardwareVerificationStatus.Inconclusive ? 3 : 2;
        }

        Console.WriteLine($"This will temporarily change {plan.Feature} from {plan.CurrentDisplay} to {plan.RequestedDisplay}, read it back, then restore the original setting.");
        if (Console.IsInputRedirected)
        {
            var skipped = verifier.ExecuteAsync(plan, approved: false).GetAwaiter().GetResult();
            Console.WriteLine("Result: SKIPPED — standard input is redirected; no interactive approval was requested.");
            Console.WriteLine($"Log: {HardwareVerificationServiceLogPath()}");
            return 2;
        }
        Console.Write($"To approve this single test, type VERIFY {plan.Feature}: ");
        string? approval = Console.ReadLine();
        bool approved = string.Equals(approval?.Trim(), $"VERIFY {plan.Feature}", StringComparison.OrdinalIgnoreCase);
        var result = verifier.ExecuteAsync(plan, approved).GetAwaiter().GetResult();
        Console.WriteLine($"Result: {result.Status.ToString().ToUpperInvariant()}");
        Console.WriteLine($"Original: {result.Original}; requested: {result.Requested}; observed: {result.Observed}; restored: {result.Restored}");
        if (!string.IsNullOrWhiteSpace(result.Message)) Console.WriteLine(result.Message);
        Console.WriteLine($"Log: {HardwareVerificationServiceLogPath()}");
        return result.Status == HardwareVerificationStatus.Pass ? 0 : result.Status == HardwareVerificationStatus.Skipped ? 2 : 1;
    }

    private static int VerifyApproved(string feature)
    {
        if (!HardwareVerificationService.Features.Contains(feature, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"Unknown verification feature '{feature}'. Supported: {string.Join('|', HardwareVerificationService.Features)}.");
        ValidateTarget(ReadTargetIdentity());
        var verifier = new HardwareVerificationService();
        var plan = verifier.Prepare(feature);
        Console.WriteLine($"Feature: {plan.Feature}");
        Console.WriteLine($"Current state: {plan.CurrentDisplay}");
        Console.WriteLine($"Proposed temporary change: {plan.RequestedDisplay}");
        Console.WriteLine($"Plan status: {plan.Status} — {plan.Message}");
        var result = verifier.ExecuteAsync(plan, approved: true).GetAwaiter().GetResult();
        Console.WriteLine($"Result: {result.Status.ToString().ToUpperInvariant()}");
        Console.WriteLine($"Original: {result.Original}; requested: {result.Requested}; observed: {result.Observed}; restored: {result.Restored}");
        if (!string.IsNullOrWhiteSpace(result.Message)) Console.WriteLine(result.Message);
        Console.WriteLine($"Log: {HardwareVerificationServiceLogPath()}");
        return result.Status switch
        {
            HardwareVerificationStatus.Pass => 0,
            HardwareVerificationStatus.Unsupported or HardwareVerificationStatus.Inconclusive => 3,
            _ => 1
        };
    }

    private static string HardwareVerificationServiceLogPath() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenVantage", "hardware-verification.jsonl");

    private static void PrintStatus()
    {
        var battery = BatteryWmi.ReadDetailed();
        var energy = EnergyDrv.ReadAll();
        var touchpad = TouchpadControl.Read();
        var thermal = ThermalModeControl.Read();
        var system = SystemTelemetry.Read(battery);
        string touchpadText = !touchpad.Supported ? $"unavailable ({touchpad.Error})" : touchpad.Enabled == true ? "Enabled" : "Disabled";

        Console.WriteLine($"Battery: {battery.Percentage:F1}%");
        Console.WriteLine($"Power: {(battery.PowerOnline ? "AC" : "Battery")}; {(battery.Charging ? "Charging" : "Not charging")}");
        Console.WriteLine($"Cycles: {battery.Cycles}");
        Console.WriteLine($"Full charge capacity: {battery.FullCapacityMWh} mWh");
        Console.WriteLine($"Touchpad: {touchpadText}");
        Console.WriteLine(thermal.Supported ? $"Lenovo Thermal (ITS): {thermal.Mode?.ToString() ?? "unknown"}; raw={thermal.RawSetting}; capability=0x{thermal.Capability:X}; dispatcher=0x{thermal.DispatcherVersion:X}" : $"Lenovo Thermal (ITS): unsupported ({thermal.Error})");
        Console.WriteLine($"Conservation Mode: {(energy.BatteryMode & EnergyDrv.ConservationBit) != 0}");
        Console.WriteLine($"Rapid Charge: {(energy.BatteryMode & EnergyDrv.RapidChargeBit) != 0}");
        var night = EnergyDrv.ParseNightCharge(energy.NightChargeCapability, energy.NightChargeState);
        Console.WriteLine(night.Supported ? $"Night Charge: {(night.Enabled ? "On" : "Off")} (state 0x{night.RawState:X8})" : "Night Charge: unsupported");
        Console.WriteLine($"Power mode: {PowerModeControl.Get()}");
        try { Console.WriteLine($"Refresh rate: {DisplayControl.CurrentRefreshRate()} Hz"); }
        catch (Exception ex) { Console.WriteLine($"Refresh rate: unavailable ({ex.Message})"); }
        Console.WriteLine($"Brightness: {DisplayControl.ReadBrightness()?.ToString() ?? "Unavailable"}%");
        Console.WriteLine($"Keyboard backlight: 0x{energy.KeyboardBacklightState:X8}");
        var autoDim = EnergyDrv.ParseBacklightToggle(energy.BacklightAutoDimCapability, energy.BacklightAutoDimState);
        var reserve = EnergyDrv.ParseBacklightToggle(energy.BacklightReserveCapability, energy.BacklightReserveState);
        Console.WriteLine(autoDim.Supported ? $"Keyboard backlight auto-dim: {(autoDim.Enabled ? "On" : "Off")} (state 0x{autoDim.RawState:X8})" : "Keyboard backlight auto-dim: unsupported");
        Console.WriteLine(reserve.Supported ? $"Keyboard backlight reserve: {(reserve.Enabled ? "On" : "Off")} (state 0x{reserve.RawState:X8})" : "Keyboard backlight reserve: unsupported");
        Console.WriteLine($"Fn Lock: 0x{energy.FnLockRaw:X8}");
        var usb = EnergyDrv.ParseAlwaysOnUsbState(energy.FnLockRaw);
        Console.WriteLine(usb.Supported ? $"Always-On USB: {(usb.Enabled ? "Enabled" : "Disabled")} (raw 0x{usb.Raw:X8})" : $"Always-On USB: unsupported (raw 0x{usb.Raw:X8})");
        Console.WriteLine($"CPU: {system.CpuPercent:F0}%");
        Console.WriteLine($"RAM: {system.RamUsedGB:F1}/{system.RamTotalGB:F1} GB");
        Console.WriteLine($"System drive free: {system.SystemDriveFreeGB:F1}/{system.SystemDriveTotalGB:F1} GB");
        Console.WriteLine($"Battery rate: charge {system.ChargeWatts:F2} W, discharge {system.DischargeWatts:F2} W; voltage {system.Voltage:F2} V");
        Console.WriteLine($"Lenovo Vantage service: {system.LenovoServiceStatus}");
        Console.WriteLine($"EnergyDrv: GBMD=0x{energy.BatteryMode:X8}, Touchpad=0x{energy.Touchpad:X8}, Camera=0x{energy.Camera:X8}, QuietMode=0x{energy.QuietMode:X8}, BatteryAdapter=0x{energy.BatteryAdapter:X8}, BatteryModeInfo=0x{energy.BatteryModeInfo:X8}, KeyboardBacklight=0x{energy.KeyboardBacklightCapability:X8}");
    }

    public static string BuildStatusJson(bool live = true) =>
        SerializeStatusSnapshot(live ? CollectStatusSnapshot() : CreateEmptySnapshot(DateTimeOffset.UtcNow, []));

    public static string SerializeStatusSnapshot(StatusSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return JsonSerializer.Serialize(snapshot, StatusJsonOptions);
    }

    public static StatusSnapshot BuildFatalErrorSnapshot(string message) =>
        CreateEmptySnapshot(DateTimeOffset.UtcNow, [new StatusError("fatal", string.IsNullOrWhiteSpace(message) ? "Unknown error." : message)]);

    public static StatusSnapshot CollectStatusSnapshot()
    {
        DateTimeOffset generatedAtUtc = DateTimeOffset.UtcNow;
        var errors = new List<StatusError>();
        var failedFeatures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void RecordError(string subsystem, string message, params string[] features)
        {
            errors.Add(new StatusError(subsystem, message));
            foreach (string feature in features)
                failedFeatures[feature] = message;
        }

        StaticSystemInfo? staticInfo = null;
        try { staticInfo = SystemTelemetry.ReadStaticInfo(); }
        catch (Exception ex) { RecordError("device", ex.Message); }

        string manufacturer = staticInfo?.Manufacturer ?? "";
        string model = staticInfo?.Model ?? "";
        string systemFamily = staticInfo?.SystemFamily ?? "";
        string bios = staticInfo?.Bios ?? "";
        string biosDate = staticInfo?.BiosDate ?? "";
        bool isVerifiedTarget = HardwareVerificationService.IsTargetIdentity(manufacturer, model, bios);

        DetailedBatteryReading? battery = null;
        BatteryStaticInfo? batteryStatic = null;
        bool batteryFailed = false;
        try
        {
            battery = BatteryWmi.ReadDetailed();
            batteryStatic = BatteryWmi.ReadStaticInfo();
        }
        catch (Exception ex)
        {
            batteryFailed = true;
            RecordError("battery", ex.Message, FeatureIds.BatteryDetails);
        }

        EnergyReading? energy = null;
        bool energyFailed = false;
        try { energy = EnergyDrv.ReadAll(); }
        catch (Exception ex)
        {
            energyFailed = true;
            RecordError("energyDrv", ex.Message,
                FeatureIds.ConservationMode, FeatureIds.RapidCharge, FeatureIds.AlwaysOnUsb,
                FeatureIds.KeyboardBacklight, FeatureIds.FnLock, FeatureIds.Camera);
        }

        PowerMode? powerMode = null;
        bool powerModeFailed = false;
        try { powerMode = PowerModeControl.Get(); }
        catch (Exception ex)
        {
            powerModeFailed = true;
            RecordError("powerMode", ex.Message, FeatureIds.WindowsPowerMode);
        }

        ThermalModeReading? thermal = null;
        bool thermalFailed = false;
        try
        {
            thermal = ThermalModeControl.Read();
            if (thermal.Supported && thermal.Error is not null)
            {
                thermalFailed = true;
                RecordError("thermalMode", thermal.Error, FeatureIds.LenovoThermalMode);
            }
        }
        catch (Exception ex)
        {
            thermalFailed = true;
            RecordError("thermalMode", ex.Message, FeatureIds.LenovoThermalMode);
        }

        DisplayModeSummary? display = null;
        bool displayFailed = false;
        try { display = DisplayControl.ReadDisplayMode(); }
        catch (Exception ex)
        {
            displayFailed = true;
            RecordError("display", ex.Message, FeatureIds.RefreshRate);
        }

        int? brightness = null;
        bool brightnessFailed = false;
        try { brightness = DisplayControl.ReadBrightness(); }
        catch (Exception ex)
        {
            brightnessFailed = true;
            RecordError("brightness", ex.Message, FeatureIds.Brightness);
        }

        TouchpadReading? touchpad = null;
        bool touchpadFailed = false;
        try { touchpad = TouchpadControl.Read(); }
        catch (Exception ex)
        {
            touchpadFailed = true;
            RecordError("touchpad", ex.Message, FeatureIds.Touchpad);
        }

        double? cpuPercent = null;
        double? ramUsedGB = null;
        double? ramTotalGB = null;
        try
        {
            cpuPercent = Math.Round(SystemTelemetry.ReadCpuPercent(allowShortSample: true), 2);
            var (used, total) = SystemTelemetry.ReadMemoryGB();
            ramUsedGB = Math.Round(used, 2);
            ramTotalGB = Math.Round(total, 2);
        }
        catch (Exception ex) { RecordError("systemMetrics", ex.Message); }

        double? driveFreeGB = null;
        double? driveTotalGB = null;
        try
        {
            var (free, total) = SystemTelemetry.ReadSystemDriveGB();
            driveFreeGB = Math.Round(free, 2);
            driveTotalGB = Math.Round(total, 2);
        }
        catch (Exception ex) { RecordError("systemDrive", ex.Message); }

        string? lenovoServiceStatus = null;
        try { lenovoServiceStatus = SystemTelemetry.ReadLenovoServiceStatus(); }
        catch (Exception ex) { RecordError("lenovoService", ex.Message); }

        bool rapidVerified = SafeIsVerified("rapid");
        bool usbVerified = SafeIsVerified("usb");
        bool powerVerified = SafeIsVerified("power");
        bool thermalVerified = SafeIsVerified("thermal");
        bool refreshVerified = SafeIsVerified("refresh");
        bool brightnessVerified = SafeIsVerified("brightness");
        bool backlightVerified = SafeIsVerified("backlight");
        bool fnLockVerified = SafeIsVerified("fnlock");

        bool conservationSupported = energy is not null && (energy.BatteryMode & 0x10000000u) != 0;
        bool? conservationEnabled = conservationSupported ? (energy!.BatteryMode & EnergyDrv.ConservationBit) != 0 : null;
        bool rapidSupported = energy is not null && (energy.BatteryMode & 0x00020000u) != 0;
        bool? rapidEnabled = rapidSupported ? (energy!.BatteryMode & EnergyDrv.RapidChargeBit) != 0 : null;
        bool backlightSupported = energy is not null && (energy.KeyboardBacklightCapability & 1u) != 0;
        int? backlightLevel = backlightSupported ? (int)((energy!.KeyboardBacklightState >> 1) & 3u) : null;
        NightChargeReading? nightCharge = energy is not null ? EnergyDrv.ParseNightCharge(energy.NightChargeCapability, energy.NightChargeState) : null;
        BacklightToggleReading? backlightAutoDim = energy is not null ? EnergyDrv.ParseBacklightToggle(energy.BacklightAutoDimCapability, energy.BacklightAutoDimState) : null;
        BacklightToggleReading? backlightReserve = energy is not null ? EnergyDrv.ParseBacklightToggle(energy.BacklightReserveCapability, energy.BacklightReserveState) : null;
        FnLockReading? fnLock = energy is not null ? EnergyDrv.ParseFnLockState(energy.FnLockRaw) : null;
        AlwaysOnUsbReading? usb = energy is not null ? EnergyDrv.ParseAlwaysOnUsbState(energy.FnLockRaw) : null;
        bool thermalSupported = thermal is { Supported: true, Mode: not null };

        double? healthPercent = battery is not null
            && battery.DesignCapacityMWh is uint design
            && design > 0
            && battery.FullCapacityMWh > 0
            && batteryStatic?.IsRelativeCapacity == false
                ? Math.Round(battery.FullCapacityMWh * 100d / design, 2)
                : null;

        string batteryDetail = batteryStatic is not null
            ? string.Join(" / ", new[] { batteryStatic.Manufacturer, batteryStatic.DeviceName, batteryStatic.Chemistry }.Where(s => !string.IsNullOrWhiteSpace(s)))
            : "Battery static details unavailable.";
        if (string.IsNullOrWhiteSpace(batteryDetail))
            batteryDetail = "Battery static details reported.";

        FeatureObservation[] observations =
        [
            new(FeatureIds.ConservationMode, "Conservation Mode", "EnergyDrv (0x831020F8)", "GBMD bit 5 / SBMC 0x03,0x05", !energyFailed, conservationSupported, true, true),
            new(FeatureIds.RapidCharge, "Rapid Charge", "EnergyDrv (0x831020F8)", "GBMD bit 2 / SBMC 0x07,0x08", !energyFailed, rapidSupported, true, rapidVerified, "rapid"),
            new(FeatureIds.NightCharge, "Night Charge", "EnergyDrv (0x83102150)", "BNMC cap 0x13 / get 0x11 / set 0x12", !energyFailed, nightCharge?.Supported == true, true, true, "nightcharge"),
            new(FeatureIds.AlwaysOnUsb, "Always-On USB", "EnergyDrv (0x831020E8)", "ALS bits 6,7 / commands 0x0A,0x0B", !energyFailed, usb?.Supported == true, true, usbVerified, "usb"),
            new(FeatureIds.WindowsPowerMode, "Windows Power Mode", "powrprof.dll", "Windows 11 overlay power scheme", !powerModeFailed, powerMode.HasValue, true, powerVerified, "power"),
            new(FeatureIds.LenovoThermalMode, "Lenovo Thermal Mode (ITS)", "LenovoProcessManagement", thermal?.Error ?? "PowerSlider ITS dispatcher", !thermalFailed, thermalSupported, true, thermalVerified, "thermal"),
            new(FeatureIds.RefreshRate, "Display Refresh Rate", "user32.dll", "EnumDisplaySettings / ChangeDisplaySettingsEx", !displayFailed, display is { SupportedRates.Length: > 0 }, true, refreshVerified, "refresh"),
            new(FeatureIds.Brightness, "Display Brightness", @"root\WMI (WmiMonitorBrightness)", "WmiMonitorBrightness / WmiSetBrightness", !brightnessFailed, brightness.HasValue, true, brightnessVerified, "brightness"),
            new(FeatureIds.KeyboardBacklight, "Keyboard Backlight", "EnergyDrv (0x83102144)", "KBLC query/set levels", !energyFailed, backlightSupported, true, backlightVerified, "backlight"),
            new(FeatureIds.KeyboardBacklightAutoDim, "Keyboard Backlight Auto-Dim", "EnergyDrv (0x83102158)", "KBLA cap 1 / get 2 / set 0x13,0x03", !energyFailed, backlightAutoDim?.Supported == true, true, true, "kbla"),
            new(FeatureIds.KeyboardBacklightReserve, "Keyboard Backlight Reserve", "EnergyDrv (0x83102154)", "KBLR cap 1 / get 2 / set 0x13,0x03", !energyFailed, backlightReserve?.Supported == true, true, true, "kblr"),
            new(FeatureIds.FnLock, "Fn Lock", "EnergyDrv (0x831020E8)", "ALS bits 9,10 / commands 0x0E,0x0F", !energyFailed, fnLock?.Supported == true, true, fnLockVerified, "fnlock"),
            new(FeatureIds.Touchpad, "Touchpad", "cfgmgr32.dll (ELAN HID)", touchpad?.Error ?? "Read-only HID PnP status", !touchpadFailed, touchpad?.Supported == true, false, false),
            new(FeatureIds.Camera, "Camera", "EnergyDrv (0x831020C4)", "Read-only EInfoCamera (0x07)", !energyFailed, !energyFailed, false, false),
            new(FeatureIds.AdapterPower, "Adapter Rated Power", "None", "Adapter rated wattage is not exposed on 21V0.", true, false, false, false),
            new(FeatureIds.BatteryDetails, "Battery Details", @"root\WMI (BatteryWmi)", batteryDetail, !batteryFailed, !batteryFailed && batteryStatic is not null, false, false)
        ];

        IReadOnlyList<FeatureCapability> capabilities = CapabilityRegistry
            .EvaluateModelScoped(isVerifiedTarget, observations)
            .Select(c => failedFeatures.TryGetValue(c.Id, out string? error)
                ? c with { State = FeatureSupportState.TransientFailure, Detail = error }
                : c)
            .ToArray();

        return new StatusSnapshot(
            SchemaVersion: StatusJsonSchemaVersion,
            Ok: errors.Count == 0,
            GeneratedAtUtc: generatedAtUtc,
            Device: new DeviceStatusInfo(manufacturer, model, systemFamily, bios, biosDate, isVerifiedTarget),
            Battery: new BatteryStatusInfo(
                Available: battery is not null,
                Percentage: battery is not null ? Math.Round(battery.Percentage, 2) : null,
                PowerOnline: battery?.PowerOnline,
                Charging: battery?.Charging,
                Discharging: battery?.Discharging,
                Cycles: battery?.Cycles,
                RemainingCapacityMWh: battery?.RemainingCapacityMWh,
                FullChargedCapacityMWh: battery?.FullCapacityMWh,
                DesignCapacityMWh: battery?.DesignCapacityMWh,
                HealthPercent: healthPercent,
                VoltageV: battery is not null ? Math.Round(battery.Voltage / 1000d, 3) : null,
                ChargeWatts: battery is not null ? Math.Round(battery.ChargeRate / 1000d, 3) : null,
                DischargeWatts: battery is not null ? Math.Round(battery.DischargeRate / 1000d, 3) : null,
                Manufacturer: batteryStatic?.Manufacturer,
                DeviceName: batteryStatic?.DeviceName,
                Chemistry: batteryStatic?.Chemistry,
                IsRelativeCapacity: batteryStatic?.IsRelativeCapacity,
                TemperatureSupported: false,
                TemperatureC: null,
                AdapterRatedWattsSupported: false,
                AdapterRatedWatts: null),
            Power: new PowerStatusInfo(
                WindowsPowerMode: powerMode,
                LenovoThermalMode: new ThermalModeStatusInfo(
                    Supported: thermalSupported,
                    Mode: thermal?.Mode,
                    RawSetting: thermal is not null ? thermal.RawSetting : null,
                    Capability: thermal is not null ? $"0x{thermal.Capability:X}" : null,
                    DispatcherVersion: thermal is not null ? $"0x{thermal.DispatcherVersion:X}" : null,
                    Verified: thermalVerified,
                    Error: thermalFailed && thermal?.Error is null
                        ? failedFeatures.GetValueOrDefault(FeatureIds.LenovoThermalMode)
                        : thermal?.Error),
                ConservationMode: new VerifiedToggleStatus(conservationSupported, conservationEnabled, isVerifiedTarget),
                RapidCharge: new VerifiedToggleStatus(rapidSupported, rapidEnabled, rapidVerified),
                NightCharge: new VerifiedToggleStatus(nightCharge?.Supported == true, nightCharge is { Supported: true } ? nightCharge.Enabled : null, isVerifiedTarget)),
            Display: new DisplayStatusInfo(
                Width: display?.Width,
                Height: display?.Height,
                RefreshRateHz: display?.RefreshRate,
                SupportedRefreshRatesHz: display?.SupportedRates ?? [],
                BrightnessSupported: brightness.HasValue,
                BrightnessPercent: brightness),
            Hardware: new HardwareStatusInfo(
                KeyboardBacklight: new KeyboardBacklightStatus(
                    Supported: backlightSupported,
                    Level: backlightLevel,
                    RawCapability: energy is not null ? $"0x{energy.KeyboardBacklightCapability:X8}" : null,
                    RawState: energy is not null ? $"0x{energy.KeyboardBacklightState:X8}" : null),
                FnLock: new VerifiedRawToggleStatus(
                    Supported: fnLock?.Supported == true,
                    Enabled: fnLock is { Supported: true } ? fnLock.Enabled : null,
                    Verified: fnLockVerified,
                    Raw: fnLock is not null ? $"0x{fnLock.Raw:X8}" : null),
                AlwaysOnUsb: new VerifiedRawToggleStatus(
                    Supported: usb?.Supported == true,
                    Enabled: usb is { Supported: true } ? usb.Enabled : null,
                    Verified: usbVerified,
                    Raw: usb is not null ? $"0x{usb.Raw:X8}" : null),
                Touchpad: new TouchpadStatusInfo(
                    Supported: touchpad?.Supported == true,
                    Enabled: touchpad?.Enabled,
                    Error: touchpadFailed ? failedFeatures.GetValueOrDefault(FeatureIds.Touchpad) : touchpad?.Error,
                    ReadOnly: true),
                Camera: new CameraStatusInfo(
                    StatusRaw: energy is not null ? $"0x{energy.Camera:X8}" : null,
                    Enabled: energy is not null ? energy.Camera == 1u : null,
                    ReadOnly: true),
                EnergyDrvRaw: energy is not null
                    ? new EnergyDrvRawStatus(
                        Gbmd: $"0x{energy.BatteryMode:X8}",
                        Touchpad: $"0x{energy.Touchpad:X8}",
                        Camera: $"0x{energy.Camera:X8}",
                        QuietMode: $"0x{energy.QuietMode:X8}",
                        BatteryAdapter: $"0x{energy.BatteryAdapter:X8}",
                        BatteryModeInfo: $"0x{energy.BatteryModeInfo:X8}",
                        KblcCap: $"0x{energy.KeyboardBacklightCapability:X8}",
                        KblcState: $"0x{energy.KeyboardBacklightState:X8}",
                        Als: $"0x{energy.FnLockRaw:X8}")
                    : null,
                KeyboardBacklightAutoDim: new VerifiedRawToggleStatus(
                    Supported: backlightAutoDim?.Supported == true,
                    Enabled: backlightAutoDim is { Supported: true } ? backlightAutoDim.Enabled : null,
                    Verified: isVerifiedTarget,
                    Raw: backlightAutoDim is not null ? $"0x{backlightAutoDim.RawState:X8}" : null),
                KeyboardBacklightReserve: new VerifiedRawToggleStatus(
                    Supported: backlightReserve?.Supported == true,
                    Enabled: backlightReserve is { Supported: true } ? backlightReserve.Enabled : null,
                    Verified: isVerifiedTarget,
                    Raw: backlightReserve is not null ? $"0x{backlightReserve.RawState:X8}" : null)),
            System: new SystemStatusInfo(
                CpuPercent: cpuPercent,
                RamUsedGB: ramUsedGB,
                RamTotalGB: ramTotalGB,
                SystemDriveFreeGB: driveFreeGB,
                SystemDriveTotalGB: driveTotalGB,
                LenovoVantageServiceStatus: lenovoServiceStatus),
            EventMonitor: new EventMonitorStatusInfo(
                KernelEventSubscribed: false,
                Mode: "FallbackPolling",
                Reason: EventMonitorFallbackReason),
            Capabilities: capabilities,
            Errors: errors);
    }

    private static StatusSnapshot CreateEmptySnapshot(DateTimeOffset generatedAtUtc, IReadOnlyList<StatusError> errors)
    {
        FeatureObservation[] observations =
        [
            new(FeatureIds.ConservationMode, "Conservation Mode", "EnergyDrv (0x831020F8)", "Not probed.", false, false, true, false),
            new(FeatureIds.RapidCharge, "Rapid Charge", "EnergyDrv (0x831020F8)", "Not probed.", false, false, true, false, "rapid"),
            new(FeatureIds.NightCharge, "Night Charge", "EnergyDrv (0x83102150)", "Not probed.", false, false, true, false, "nightcharge"),
            new(FeatureIds.AlwaysOnUsb, "Always-On USB", "EnergyDrv (0x831020E8)", "Not probed.", false, false, true, false, "usb"),
            new(FeatureIds.WindowsPowerMode, "Windows Power Mode", "powrprof.dll", "Not probed.", false, false, true, false, "power"),
            new(FeatureIds.LenovoThermalMode, "Lenovo Thermal Mode (ITS)", "LenovoProcessManagement", "Not probed.", false, false, true, false, "thermal"),
            new(FeatureIds.RefreshRate, "Display Refresh Rate", "user32.dll", "Not probed.", false, false, true, false, "refresh"),
            new(FeatureIds.Brightness, "Display Brightness", @"root\WMI (WmiMonitorBrightness)", "Not probed.", false, false, true, false, "brightness"),
            new(FeatureIds.KeyboardBacklight, "Keyboard Backlight", "EnergyDrv (0x83102144)", "Not probed.", false, false, true, false, "backlight"),
            new(FeatureIds.KeyboardBacklightAutoDim, "Keyboard Backlight Auto-Dim", "EnergyDrv (0x83102158)", "Not probed.", false, false, true, false, "kbla"),
            new(FeatureIds.KeyboardBacklightReserve, "Keyboard Backlight Reserve", "EnergyDrv (0x83102154)", "Not probed.", false, false, true, false, "kblr"),
            new(FeatureIds.FnLock, "Fn Lock", "EnergyDrv (0x831020E8)", "Not probed.", false, false, true, false, "fnlock"),
            new(FeatureIds.Touchpad, "Touchpad", "cfgmgr32.dll (ELAN HID)", "Not probed.", false, false, false, false),
            new(FeatureIds.Camera, "Camera", "EnergyDrv (0x831020C4)", "Not probed.", false, false, false, false),
            new(FeatureIds.AdapterPower, "Adapter Rated Power", "None", "Adapter rated wattage is not exposed on 21V0.", true, false, false, false),
            new(FeatureIds.BatteryDetails, "Battery Details", @"root\WMI (BatteryWmi)", "Not probed.", false, false, false, false)
        ];

        return new StatusSnapshot(
            SchemaVersion: StatusJsonSchemaVersion,
            Ok: errors.Count == 0,
            GeneratedAtUtc: generatedAtUtc,
            Device: new DeviceStatusInfo("", "", "", "", "", false),
            Battery: new BatteryStatusInfo(false, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null, false, null),
            Power: new PowerStatusInfo(
                null,
                new ThermalModeStatusInfo(false, null, null, null, null, false, null),
                new VerifiedToggleStatus(false, null, false),
                new VerifiedToggleStatus(false, null, false),
                new VerifiedToggleStatus(false, null, false)),
            Display: new DisplayStatusInfo(null, null, null, [], false, null),
            Hardware: new HardwareStatusInfo(
                new KeyboardBacklightStatus(false, null, null, null),
                new VerifiedRawToggleStatus(false, null, false, null),
                new VerifiedRawToggleStatus(false, null, false, null),
                new TouchpadStatusInfo(false, null, null, true),
                new CameraStatusInfo(null, null, true),
                null,
                new VerifiedRawToggleStatus(false, null, false, null),
                new VerifiedRawToggleStatus(false, null, false, null)),
            System: new SystemStatusInfo(null, null, null, null, null, null),
            EventMonitor: new EventMonitorStatusInfo(false, "FallbackPolling", EventMonitorFallbackReason),
            Capabilities: CapabilityRegistry.EvaluateModelScoped(false, observations),
            Errors: errors);
    }

    private static bool SafeIsVerified(string feature)
    {
        try { return HardwareVerificationService.IsVerified(feature); }
        catch { return false; }
    }

    private static int WatchE8(int seconds)
    {
        int duration = Math.Clamp(seconds, 1, 120);
        uint previous = EnergyDrv.ReadFnLockState();
        int samples = 1;
        int changes = 0;
        var timer = Stopwatch.StartNew();
        Console.WriteLine($"{DateTimeOffset.Now:O} baseline raw=0x{previous:X8} {DecodeE8(previous)}");
        while (timer.Elapsed < TimeSpan.FromSeconds(duration))
        {
            Thread.Sleep(200);
            if (timer.Elapsed >= TimeSpan.FromSeconds(duration)) break;
            uint current = EnergyDrv.ReadFnLockState();
            samples++;
            if (current == previous) continue;
            Console.WriteLine($"{DateTimeOffset.Now:O} raw 0x{previous:X8} -> 0x{current:X8} diff=0x{(previous ^ current):X8} {DecodeE8(current)}");
            previous = current;
            changes++;
        }
        timer.Stop();
        Console.WriteLine($"Summary: duration={timer.Elapsed.TotalSeconds:F1}s; samples={samples}; changes={changes}");
        return 0;
    }

    private static string DecodeE8(uint raw) =>
        $"USB cap={((raw & 0x40) != 0 ? "supported" : "unsupported")} state={((raw & 0x80) != 0 ? "Enabled" : "Disabled")}; Fn Lock cap={((raw & 0x200) != 0 ? "supported" : "unsupported")} state={((raw & 0x400) != 0 ? "Enabled" : "Disabled")}";
}
