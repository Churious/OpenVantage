using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVantage.Core;
using OpenVantage.Core.Linux;

namespace OpenVantage.LinuxCli;

public static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static int Main(string[] args)
    {
        string? sysfsRoot = null;
        var filtered = new List<string>(args.Length);
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--sysfs", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                sysfsRoot = args[++i];
                continue;
            }
            filtered.Add(args[i]);
        }

        if (filtered.Count == 0 || filtered[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        string cmd = filtered[0].ToLowerInvariant();
        if (cmd == "validate-profiles")
        {
            string dir = filtered.Count > 1 ? filtered[1] : "profiles";
            return ValidateProfiles(dir);
        }

        var backend = new LinuxHardwareBackend(sysfsRoot);
        bool json = filtered.Any(a => a.Equals("--json", StringComparison.OrdinalIgnoreCase));

        return cmd switch
        {
            "status" => RunStatus(backend, json),
            "probe" => RunProbe(backend, json),
            "conservation" => RunToggle(filtered, backend.SetConservationMode, "conservation"),
            "usb" => RunToggle(filtered, backend.SetAlwaysOnUsb, "usb"),
            "fnlock" => RunToggle(filtered, backend.SetFnLock, "fnlock"),
            "thermal" => RunThermal(filtered, backend),
            "backlight" => RunBacklight(filtered, backend),
            "brightness" => RunBrightness(filtered, backend),
            _ => UnknownCommand(cmd)
        };
    }

    private static int RunStatus(LinuxHardwareBackend backend, bool json)
    {
        LinuxHardwareStatus status = backend.ReadStatus();
        if (json)
        {
            var payload = new
            {
                schemaVersion = 1,
                ok = status.Errors.Count == 0,
                platform = "linux",
                timestamp = DateTimeOffset.UtcNow.ToString("O"),
                system = new
                {
                    model = status.Discovery.ProductName,
                    productVersion = status.Discovery.ProductVersion,
                    bios = status.Discovery.BiosVersion
                },
                battery = status.Battery,
                hardware = new
                {
                    conservationMode = status.ConservationMode,
                    alwaysOnUsb = status.AlwaysOnUsb,
                    fnLock = status.FnLock,
                    thermalProfile = status.PlatformProfile,
                    thermalChoices = status.Discovery.PlatformProfileChoices,
                    keyboardBacklightLevel = status.KeyboardBacklightLevel,
                    keyboardBacklightMax = status.KeyboardBacklightMax,
                    brightnessPercent = status.BrightnessPercent
                },
                capabilities = status.Capabilities,
                errors = status.Errors
            };
            Console.WriteLine(JsonSerializer.Serialize(payload, JsonOptions));
            return status.Errors.Count == 0 ? 0 : 4;
        }

        Console.WriteLine($"Model:        {status.Discovery.ProductName ?? "Unknown"} ({status.Discovery.ProductVersion ?? "--"})");
        Console.WriteLine($"BIOS:         {status.Discovery.BiosVersion ?? "Unknown"}");
        Console.WriteLine($"Battery:      {(status.Battery.Present ? $"{status.Battery.Percent?.ToString() ?? "--"}% ({status.Battery.Status ?? "--"})" : "Not detected")}");
        if (status.Battery.PowerWatts is double w)
            Console.WriteLine($"Power:        {w:F2} W");
        if (status.Battery.HealthPercent is double h)
            Console.WriteLine($"Health:       {h:F1}% ({status.Battery.FullChargeMwh} / {status.Battery.DesignCapacityMwh} mWh, {status.Battery.CycleCount?.ToString() ?? "--"} cycles)");
        Console.WriteLine($"Conservation: {FormatBool(status.ConservationMode)}");
        Console.WriteLine($"Always-On USB:{FormatBool(status.AlwaysOnUsb)}");
        Console.WriteLine($"Fn Lock:      {FormatBool(status.FnLock)}");
        Console.WriteLine($"Thermal:      {status.PlatformProfile ?? "Unsupported"}");
        Console.WriteLine($"Backlight:    {(status.KeyboardBacklightLevel is int lv ? $"{lv}/{status.KeyboardBacklightMax ?? 2}" : "Unsupported")}");
        Console.WriteLine($"Brightness:   {(status.BrightnessPercent is int bp ? $"{bp}%" : "Unsupported")}");
        return status.Errors.Count == 0 ? 0 : 4;
    }

    private static int RunProbe(LinuxHardwareBackend backend, bool json)
    {
        LinuxHardwareStatus status = backend.ReadStatus();
        if (json)
        {
            var report = new
            {
                schemaVersion = 1,
                kind = "linux-readonly-probe",
                timestamp = DateTimeOffset.UtcNow.ToString("O"),
                discovery = status.Discovery,
                battery = status.Battery,
                capabilities = status.Capabilities,
                errors = status.Errors
            };
            Console.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
            return 0;
        }

        Console.WriteLine("OpenVantage Linux Read-Only Hardware Probe");
        Console.WriteLine($"Sysfs root:        {status.Discovery.SysfsRoot}");
        Console.WriteLine($"Product name:      {status.Discovery.ProductName ?? "<none>"}");
        Console.WriteLine($"Product version:   {status.Discovery.ProductVersion ?? "<none>"}");
        Console.WriteLine($"BIOS version:      {status.Discovery.BiosVersion ?? "<none>"}");
        Console.WriteLine($"ideapad_acpi path: {status.Discovery.IdeapadDevicePath ?? "<none>"}");
        Console.WriteLine($"ideapad nodes:     {(status.Discovery.AvailableIdeapadNodes.Count > 0 ? string.Join(", ", status.Discovery.AvailableIdeapadNodes) : "<none>")}");
        Console.WriteLine($"platform_profile:  {status.PlatformProfile ?? "<none>"} (choices: {(status.Discovery.PlatformProfileChoices.Count > 0 ? string.Join(", ", status.Discovery.PlatformProfileChoices) : "<none>")})");
        Console.WriteLine($"Battery path:      {status.Discovery.BatteryPath ?? "<none>"}");
        Console.WriteLine($"Kbd backlight:     {status.Discovery.KeyboardBacklightPath ?? "<none>"}");
        Console.WriteLine($"Display backlight: {status.Discovery.DisplayBacklightPath ?? "<none>"}");
        return 0;
    }

    private static int RunToggle(List<string> args, Func<bool, LinuxWriteResult> setter, string name)
    {
        if (args.Count < 2 || args[1].ToLowerInvariant() is not ("on" or "off"))
        {
            Console.Error.WriteLine($"Usage: openvantage-cli {name} on|off");
            return 1;
        }

        bool enabled = args[1].Equals("on", StringComparison.OrdinalIgnoreCase);
        return EmitWriteResult(setter(enabled));
    }

    private static int RunThermal(List<string> args, LinuxHardwareBackend backend)
    {
        if (args.Count < 2)
        {
            Console.Error.WriteLine("Usage: openvantage-cli thermal intelligent|battery|performance");
            return 1;
        }
        return EmitWriteResult(backend.SetThermalMode(args[1]));
    }

    private static int RunBacklight(List<string> args, LinuxHardwareBackend backend)
    {
        if (args.Count < 2)
        {
            Console.Error.WriteLine("Usage: openvantage-cli backlight off|low|high|0|1|2");
            return 1;
        }

        int level = args[1].ToLowerInvariant() switch
        {
            "off" or "0" => 0,
            "low" or "1" => 1,
            "high" or "2" => 2,
            _ => int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : -1
        };
        if (level < 0)
        {
            Console.Error.WriteLine("Invalid backlight level. Use off, low, high, or an integer.");
            return 1;
        }

        return EmitWriteResult(backend.SetKeyboardBacklight(level));
    }

    private static int RunBrightness(List<string> args, LinuxHardwareBackend backend)
    {
        if (args.Count < 2 || !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct))
        {
            Console.Error.WriteLine("Usage: openvantage-cli brightness <0-100>");
            return 1;
        }

        return EmitWriteResult(backend.SetBrightnessPercent(pct));
    }

    private static int EmitWriteResult(LinuxWriteResult result)
    {
        if (result.Success)
        {
            Console.WriteLine(result.Message);
            return 0;
        }

        Console.Error.WriteLine(result.Message);
        return result.RequiresElevation ? 2 : 1;
    }

    private static int ValidateProfiles(string dir)
    {
        IReadOnlyList<ModelProfileValidationResult> results = ModelProfileLoader.ValidateDirectory(dir);
        int failed = 0;
        foreach (ModelProfileValidationResult item in results)
        {
            if (item.IsValid)
            {
                Console.WriteLine($"PASS: {Path.GetFileName(item.FilePath)} ({item.Profile!.Id}, {item.Profile.Features.Count} features)");
            }
            else
            {
                failed++;
                Console.Error.WriteLine($"FAIL: {item.FilePath}");
                foreach (string error in item.Errors)
                    Console.Error.WriteLine($"  - {error}");
            }
        }

        return failed == 0 ? 0 : 1;
    }

    private static int UnknownCommand(string cmd)
    {
        Console.Error.WriteLine($"Unknown command: {cmd}");
        PrintUsage();
        return 1;
    }

    private static string FormatBool(bool? value) => value switch
    {
        true => "On",
        false => "Off",
        null => "Unsupported"
    };

    private static void PrintUsage()
    {
        Console.WriteLine("OpenVantage Linux CLI (sysfs backend)");
        Console.WriteLine("Commands:");
        Console.WriteLine("  status [--json]                          Show hardware status and capabilities");
        Console.WriteLine("  probe [--json]                           Read-only sysfs discovery dump for model PRs");
        Console.WriteLine("  conservation on|off                      Toggle battery conservation mode");
        Console.WriteLine("  usb on|off                               Toggle Always-On USB");
        Console.WriteLine("  fnlock on|off                            Toggle Fn Lock");
        Console.WriteLine("  thermal intelligent|battery|performance  Set ACPI platform_profile");
        Console.WriteLine("  backlight off|low|high                   Set keyboard backlight level");
        Console.WriteLine("  brightness <0-100>                       Set display backlight percent");
        Console.WriteLine("  validate-profiles [dir]                  Validate profiles/*.json");
        Console.WriteLine("Options:");
        Console.WriteLine("  --sysfs <path>                           Override /sys root (testing)");
    }
}
