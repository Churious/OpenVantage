using System.Globalization;

namespace OpenVantage.Core.Linux;

public sealed record LinuxSysfsDiscovery(
    string SysfsRoot,
    string? ProductName,
    string? ProductVersion,
    string? BiosVersion,
    string? IdeapadDevicePath,
    string? BatteryPath,
    string? AcAdapterPath,
    string? PlatformProfilePath,
    string? PlatformProfileChoicesPath,
    string? KeyboardBacklightPath,
    string? DisplayBacklightPath,
    IReadOnlyList<string> AvailableIdeapadNodes,
    IReadOnlyList<string> PlatformProfileChoices);

public sealed record LinuxBatteryStatus(
    bool Present,
    int? Percent,
    string? Status,
    bool? AcOnline,
    double? PowerWatts,
    double? VoltageVolts,
    int? CycleCount,
    int? FullChargeMwh,
    int? DesignCapacityMwh,
    double? HealthPercent,
    string? Manufacturer,
    string? ModelName,
    string? Technology,
    int? ChargeStartThreshold,
    int? ChargeEndThreshold);

public sealed record LinuxCapabilityStatus(
    string Id,
    string State,
    string Backend,
    string Detail);

public sealed record LinuxHardwareStatus(
    LinuxSysfsDiscovery Discovery,
    LinuxBatteryStatus Battery,
    bool? ConservationMode,
    bool? AlwaysOnUsb,
    bool? FnLock,
    string? PlatformProfile,
    int? KeyboardBacklightLevel,
    int? KeyboardBacklightMax,
    int? BrightnessPercent,
    IReadOnlyList<LinuxCapabilityStatus> Capabilities,
    IReadOnlyList<string> Errors);

public sealed record LinuxWriteResult(
    bool Success,
    bool RequiresElevation,
    string Message,
    string? ReadbackValue = null);

public sealed class LinuxHardwareBackend
{
    private readonly string _sysfsRoot;

    public LinuxHardwareBackend(string? sysfsRoot = null)
    {
        _sysfsRoot = string.IsNullOrWhiteSpace(sysfsRoot) ? "/sys" : sysfsRoot;
    }

    public LinuxSysfsDiscovery Discover()
    {
        string dmiDir = Path.Combine(_sysfsRoot, "class", "dmi", "id");
        string? productName = ReadTrimmed(Path.Combine(dmiDir, "product_name"));
        string? productVersion = ReadTrimmed(Path.Combine(dmiDir, "product_version"));
        string? biosVersion = ReadTrimmed(Path.Combine(dmiDir, "bios_version"));

        string? ideapadPath = FindFirstMatchingDirectory(
            Path.Combine(_sysfsRoot, "bus", "platform", "drivers", "ideapad_acpi"),
            name => name.StartsWith("VPC", StringComparison.OrdinalIgnoreCase));

        var ideapadNodes = new List<string>();
        if (ideapadPath is not null)
        {
            foreach (string candidate in new[] { "conservation_mode", "usb_charging", "fn_lock", "camera_power", "fan_mode" })
            {
                if (File.Exists(Path.Combine(ideapadPath, candidate)))
                    ideapadNodes.Add(candidate);
            }
        }

        string powerSupplyDir = Path.Combine(_sysfsRoot, "class", "power_supply");
        string? batteryPath = FindFirstMatchingDirectory(
            powerSupplyDir,
            name => name.StartsWith("BAT", StringComparison.OrdinalIgnoreCase));
        string? acPath = FindFirstMatchingDirectory(
            powerSupplyDir,
            name => name.StartsWith("AC", StringComparison.OrdinalIgnoreCase)
                 || name.StartsWith("ADP", StringComparison.OrdinalIgnoreCase));

        string acpiFirmwareDir = Path.Combine(_sysfsRoot, "firmware", "acpi");
        string profilePath = Path.Combine(acpiFirmwareDir, "platform_profile");
        string choicesPath = Path.Combine(acpiFirmwareDir, "platform_profile_choices");
        string? foundProfilePath = File.Exists(profilePath) ? profilePath : null;
        string? foundChoicesPath = File.Exists(choicesPath) ? choicesPath : null;

        string[] choices = foundChoicesPath is not null
            ? (ReadTrimmed(foundChoicesPath)?.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [])
            : [];

        string? kbdBacklightPath = FindFirstMatchingDirectory(
            Path.Combine(_sysfsRoot, "class", "leds"),
            name => name.Contains("kbd_backlight", StringComparison.OrdinalIgnoreCase));

        string? displayBacklightPath = FindFirstMatchingDirectory(
            Path.Combine(_sysfsRoot, "class", "backlight"),
            name => !string.IsNullOrWhiteSpace(name));

        return new LinuxSysfsDiscovery(
            _sysfsRoot,
            productName,
            productVersion,
            biosVersion,
            ideapadPath,
            batteryPath,
            acPath,
            foundProfilePath,
            foundChoicesPath,
            kbdBacklightPath,
            displayBacklightPath,
            ideapadNodes,
            choices);
    }

    public LinuxHardwareStatus ReadStatus()
    {
        LinuxSysfsDiscovery d = Discover();
        var errors = new List<string>();
        var caps = new List<LinuxCapabilityStatus>();

        LinuxBatteryStatus battery = ReadBattery(d.BatteryPath, d.AcAdapterPath, errors);

        bool? conservation = ReadBinaryNode(d.IdeapadDevicePath, "conservation_mode", "conservation", caps, errors);
        bool? usb = ReadBinaryNode(d.IdeapadDevicePath, "usb_charging", "always_on_usb", caps, errors);
        bool? fnLock = ReadBinaryNode(d.IdeapadDevicePath, "fn_lock", "fn_lock", caps, errors);

        string? platformProfile = null;
        if (d.PlatformProfilePath is not null)
        {
            platformProfile = ReadTrimmed(d.PlatformProfilePath);
            bool writable = HasWriteAccess(d.PlatformProfilePath);
            caps.Add(new LinuxCapabilityStatus(
                "thermal_mode",
                writable ? nameof(CoreCapabilityState.VerifiedReadWrite) : nameof(CoreCapabilityState.RequiresElevation),
                "sysfs /sys/firmware/acpi/platform_profile",
                writable
                    ? $"choices: {string.Join(", ", d.PlatformProfileChoices)}"
                    : "Read-only for current user; install linux/99-openvantage.rules or run with sudo to write."));
        }
        else
        {
            caps.Add(new LinuxCapabilityStatus(
                "thermal_mode",
                nameof(CoreCapabilityState.UnsupportedOnHardware),
                "sysfs /sys/firmware/acpi/platform_profile",
                "ACPI platform_profile not exposed by kernel."));
        }

        int? kbdLevel = null;
        int? kbdMax = null;
        if (d.KeyboardBacklightPath is not null)
        {
            string brightnessFile = Path.Combine(d.KeyboardBacklightPath, "brightness");
            kbdLevel = ReadInt(brightnessFile);
            kbdMax = ReadInt(Path.Combine(d.KeyboardBacklightPath, "max_brightness"));
            bool writable = HasWriteAccess(brightnessFile);
            caps.Add(new LinuxCapabilityStatus(
                "keyboard_backlight",
                writable ? nameof(CoreCapabilityState.VerifiedReadWrite) : nameof(CoreCapabilityState.RequiresElevation),
                $"sysfs {brightnessFile}",
                writable ? $"levels 0..{kbdMax ?? 2}" : "Requires udev write permission or sudo."));
        }
        else
        {
            caps.Add(new LinuxCapabilityStatus(
                "keyboard_backlight",
                nameof(CoreCapabilityState.UnsupportedOnHardware),
                "sysfs /sys/class/leds/*kbd_backlight",
                "No keyboard backlight LED node found."));
        }

        int? brightnessPct = null;
        if (d.DisplayBacklightPath is not null)
        {
            string bFile = Path.Combine(d.DisplayBacklightPath, "brightness");
            int? cur = ReadInt(bFile);
            int? max = ReadInt(Path.Combine(d.DisplayBacklightPath, "max_brightness"));
            if (cur is int c && max is int m && m > 0)
                brightnessPct = (int)Math.Clamp(Math.Round(c * 100.0 / m), 0, 100);

            bool writable = HasWriteAccess(bFile);
            caps.Add(new LinuxCapabilityStatus(
                "brightness",
                writable ? nameof(CoreCapabilityState.VerifiedReadWrite) : nameof(CoreCapabilityState.RequiresElevation),
                $"sysfs {bFile}",
                writable ? "Backlight sysfs node writable." : "Requires video group / udev permission or sudo."));
        }
        else
        {
            caps.Add(new LinuxCapabilityStatus(
                "brightness",
                nameof(CoreCapabilityState.UnsupportedOnHardware),
                "sysfs /sys/class/backlight",
                "No display backlight node found."));
        }

        caps.Add(new LinuxCapabilityStatus(
            "battery_details",
            battery.Present ? nameof(CoreCapabilityState.VerifiedReadOnly) : nameof(CoreCapabilityState.UnsupportedOnHardware),
            d.BatteryPath is not null ? $"sysfs {d.BatteryPath}" : "sysfs /sys/class/power_supply/BAT*",
            battery.Present ? "Read-only power_supply sysfs telemetry." : "No battery power_supply node found."));

        return new LinuxHardwareStatus(
            d,
            battery,
            conservation,
            usb,
            fnLock,
            platformProfile,
            kbdLevel,
            kbdMax,
            brightnessPct,
            caps,
            errors);
    }

    public LinuxWriteResult SetConservationMode(bool enabled) =>
        WriteIdeapadBinaryNode("conservation_mode", enabled, "Conservation mode");

    public LinuxWriteResult SetAlwaysOnUsb(bool enabled) =>
        WriteIdeapadBinaryNode("usb_charging", enabled, "Always-On USB");

    public LinuxWriteResult SetFnLock(bool enabled) =>
        WriteIdeapadBinaryNode("fn_lock", enabled, "Fn Lock");

    public LinuxWriteResult SetThermalMode(string requestedMode)
    {
        LinuxSysfsDiscovery d = Discover();
        if (d.PlatformProfilePath is null)
            return new LinuxWriteResult(false, false, "ACPI platform_profile is not available on this system.");

        string target = MapThermalProfile(requestedMode, d.PlatformProfileChoices);
        if (d.PlatformProfileChoices.Count > 0
            && !d.PlatformProfileChoices.Contains(target, StringComparer.OrdinalIgnoreCase))
        {
            return new LinuxWriteResult(false, false, $"Profile '{target}' is not supported. Choices: {string.Join(", ", d.PlatformProfileChoices)}");
        }

        return WriteAndVerify(d.PlatformProfilePath, target, "Thermal mode");
    }

    public LinuxWriteResult SetKeyboardBacklight(int level)
    {
        LinuxSysfsDiscovery d = Discover();
        if (d.KeyboardBacklightPath is null)
            return new LinuxWriteResult(false, false, "Keyboard backlight sysfs node not found.");

        int max = ReadInt(Path.Combine(d.KeyboardBacklightPath, "max_brightness")) ?? 2;
        if (level < 0 || level > max)
            return new LinuxWriteResult(false, false, $"Keyboard backlight level must be between 0 and {max}.");

        string path = Path.Combine(d.KeyboardBacklightPath, "brightness");
        return WriteAndVerify(path, level.ToString(CultureInfo.InvariantCulture), "Keyboard backlight");
    }

    public LinuxWriteResult SetBrightnessPercent(int percent)
    {
        if (percent < 0 || percent > 100)
            return new LinuxWriteResult(false, false, "Brightness percent must be between 0 and 100.");

        LinuxSysfsDiscovery d = Discover();
        if (d.DisplayBacklightPath is null)
            return new LinuxWriteResult(false, false, "Display backlight sysfs node not found.");

        int? max = ReadInt(Path.Combine(d.DisplayBacklightPath, "max_brightness"));
        if (max is not int maxVal || maxVal <= 0)
            return new LinuxWriteResult(false, false, "Could not read backlight max_brightness.");

        int raw = (int)Math.Clamp(Math.Round(percent * maxVal / 100.0), 0, maxVal);
        string path = Path.Combine(d.DisplayBacklightPath, "brightness");
        return WriteAndVerify(path, raw.ToString(CultureInfo.InvariantCulture), "Display brightness");
    }

    public static string MapThermalProfile(string requested, IReadOnlyList<string> choices)
    {
        string normalized = requested.Trim().ToLowerInvariant();
        return normalized switch
        {
            "battery" or "battery-saving" or "low-power" or "quiet" =>
                choices.FirstOrDefault(c => c.Equals("low-power", StringComparison.OrdinalIgnoreCase))
                ?? choices.FirstOrDefault(c => c.Equals("quiet", StringComparison.OrdinalIgnoreCase))
                ?? "low-power",
            "performance" or "extreme" => "performance",
            "intelligent" or "balanced" or "auto" => "balanced",
            _ => normalized
        };
    }

    private LinuxWriteResult WriteIdeapadBinaryNode(string nodeName, bool enabled, string displayName)
    {
        LinuxSysfsDiscovery d = Discover();
        if (d.IdeapadDevicePath is null)
            return new LinuxWriteResult(false, false, "ideapad_acpi driver node not found under /sys/bus/platform/drivers/ideapad_acpi.");

        string nodePath = Path.Combine(d.IdeapadDevicePath, nodeName);
        if (!File.Exists(nodePath))
            return new LinuxWriteResult(false, false, $"{displayName} sysfs node '{nodeName}' is not exposed on this hardware.");

        return WriteAndVerify(nodePath, enabled ? "1" : "0", displayName);
    }

    private static LinuxWriteResult WriteAndVerify(string path, string value, string displayName)
    {
        try
        {
            File.WriteAllText(path, value);
        }
        catch (UnauthorizedAccessException)
        {
            return new LinuxWriteResult(
                false,
                true,
                $"Permission denied writing {path}. Install linux/99-openvantage.rules or run with sudo.");
        }
        catch (IOException ex)
        {
            return new LinuxWriteResult(false, false, $"Failed to write {displayName} ({path}): {ex.Message}");
        }

        string? readback = ReadTrimmed(path);
        bool matched = string.Equals(readback, value, StringComparison.OrdinalIgnoreCase);
        return matched
            ? new LinuxWriteResult(true, false, $"{displayName} set to '{value}' (readback verified).", readback)
            : new LinuxWriteResult(false, false, $"{displayName} write sent '{value}', but readback returned '{readback ?? "<unreadable>"}'.", readback);
    }

    private static bool? ReadBinaryNode(
        string? ideapadPath,
        string nodeName,
        string capId,
        List<LinuxCapabilityStatus> caps,
        List<string> errors)
    {
        if (ideapadPath is null)
        {
            caps.Add(new LinuxCapabilityStatus(capId, nameof(CoreCapabilityState.UnsupportedOnHardware), $"sysfs ideapad_acpi/{nodeName}", "ideapad_acpi driver not detected."));
            return null;
        }

        string path = Path.Combine(ideapadPath, nodeName);
        if (!File.Exists(path))
        {
            caps.Add(new LinuxCapabilityStatus(capId, nameof(CoreCapabilityState.UnsupportedOnHardware), $"sysfs {path}", $"Node '{nodeName}' not exposed on this hardware."));
            return null;
        }

        string? raw = ReadTrimmed(path);
        bool? value = raw switch
        {
            "1" => true,
            "0" => false,
            _ => null
        };
        if (value is null)
            errors.Add($"Unexpected value '{raw}' in {path}");

        bool writable = HasWriteAccess(path);
        caps.Add(new LinuxCapabilityStatus(
            capId,
            writable ? nameof(CoreCapabilityState.VerifiedReadWrite) : nameof(CoreCapabilityState.RequiresElevation),
            $"sysfs {path}",
            writable ? "Writable sysfs node." : "Read-only for current user; install linux/99-openvantage.rules or run with sudo to write."));

        return value;
    }

    private static LinuxBatteryStatus ReadBattery(string? batteryPath, string? acPath, List<string> errors)
    {
        if (batteryPath is null)
        {
            return new LinuxBatteryStatus(false, null, null, null, null, null, null, null, null, null, null, null, null, null, null);
        }

        int? percent = ReadInt(Path.Combine(batteryPath, "capacity"));
        string? status = ReadTrimmed(Path.Combine(batteryPath, "status"));
        bool? acOnline = acPath is not null ? ReadInt(Path.Combine(acPath, "online")) == 1 : null;

        long? powerUw = ReadLong(Path.Combine(batteryPath, "power_now"));
        long? voltageUv = ReadLong(Path.Combine(batteryPath, "voltage_now"));
        long? currentUa = ReadLong(Path.Combine(batteryPath, "current_now"));
        double? voltageV = voltageUv is long uv && uv > 0 ? Math.Round(uv / 1_000_000.0, 2) : null;
        double? powerW = null;
        if (powerUw is long uw && uw >= 0)
            powerW = Math.Round(uw / 1_000_000.0, 2);
        else if (currentUa is long ua && voltageUv is long v && ua >= 0 && v > 0)
            powerW = Math.Round((ua / 1_000_000.0) * (v / 1_000_000.0), 2);

        int? cycles = ReadInt(Path.Combine(batteryPath, "cycle_count"));
        long? energyFullUwh = ReadLong(Path.Combine(batteryPath, "energy_full"));
        long? energyDesignUwh = ReadLong(Path.Combine(batteryPath, "energy_full_design"));
        int? fullMwh = energyFullUwh is long ef && ef > 0 ? (int)Math.Round(ef / 1000.0) : null;
        int? designMwh = energyDesignUwh is long ed && ed > 0 ? (int)Math.Round(ed / 1000.0) : null;
        double? healthPct = fullMwh is int fm && designMwh is int dm && dm > 0
            ? Math.Round(fm * 100.0 / dm, 1)
            : null;

        if (percent is null && status is null)
            errors.Add($"Battery directory {batteryPath} has no readable capacity or status.");

        return new LinuxBatteryStatus(
            true,
            percent,
            status,
            acOnline,
            powerW,
            voltageV,
            cycles,
            fullMwh,
            designMwh,
            healthPct,
            ReadTrimmed(Path.Combine(batteryPath, "manufacturer")),
            ReadTrimmed(Path.Combine(batteryPath, "model_name")),
            ReadTrimmed(Path.Combine(batteryPath, "technology")),
            ReadInt(Path.Combine(batteryPath, "charge_control_start_threshold")),
            ReadInt(Path.Combine(batteryPath, "charge_control_end_threshold")));
    }

    private static string? FindFirstMatchingDirectory(string parentDir, Func<string, bool> predicate)
    {
        if (!Directory.Exists(parentDir))
            return null;

        try
        {
            return Directory.EnumerateDirectories(parentDir)
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(d => predicate(Path.GetFileName(d)));
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadTrimmed(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            string value = File.ReadAllText(path).Trim();
            return string.IsNullOrEmpty(value) ? null : value;
        }
        catch
        {
            return null;
        }
    }

    private static int? ReadInt(string path) =>
        ReadTrimmed(path) is string s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;

    private static long? ReadLong(string path) =>
        ReadTrimmed(path) is string s && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : null;

    private static bool HasWriteAccess(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
