using System.Text.Json;
using OpenVantage.Core;
using OpenVantage.Core.Linux;

int checks = 0;

void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException($"Check failed: {message}");
    checks++;
}

string repoRoot = FindRepoRoot();
string tempRoot = Path.Combine(Path.GetTempPath(), "OpenVantage-CoreChecks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempRoot);

try
{
    // 1. Validate shipped profiles/
    string profilesDir = Path.Combine(repoRoot, "profiles");
    IReadOnlyList<ModelProfileValidationResult> shipped = ModelProfileLoader.ValidateDirectory(profilesDir);
    Check(shipped.Count >= 1, "At least one model profile must exist in profiles/.");
    foreach (ModelProfileValidationResult result in shipped)
        Check(result.IsValid, $"Shipped profile {result.FilePath} failed validation: {string.Join("; ", result.Errors)}");

    ModelProfile[] loadedProfiles = shipped.Where(r => r.Profile is not null).Select(r => r.Profile!).ToArray();
    ModelProfile? matched21v0 = ModelProfileLoader.FindByModel(loadedProfiles, "21V0CTO1WW");
    Check(matched21v0 is not null && matched21v0.Id == "thinkbook-14-g9-ahp-21v0", "FindByModel must match 21V0 prefix.");
    Check(ModelProfileLoader.FindByModel(loadedProfiles, "UNKNOWN-9999") is null, "FindByModel must return null for unknown model.");

    // 2. Reject invalid profiles (missing evidence for VerifiedReadWrite, bad state, bad slug, duplicate IDs)
    string badDir = Path.Combine(tempRoot, "bad-profiles");
    Directory.CreateDirectory(badDir);

    string noEvidencePath = Path.Combine(badDir, "no-evidence.json");
    File.WriteAllText(noEvidencePath, """
        {
          "schemaVersion": 1,
          "id": "sample-laptop",
          "modelPrefixes": ["99AA"],
          "displayName": "Sample Laptop",
          "maintainerTier": "community",
          "platforms": { "windows": true, "linux": false },
          "features": [
            { "id": "conservation", "platform": "windows", "state": "VerifiedReadWrite", "backend": "EnergyDrv" }
          ]
        }
        """);
    ModelProfileValidationResult noEvidenceRes = ModelProfileLoader.LoadAndValidateFile(noEvidencePath);
    Check(!noEvidenceRes.IsValid && noEvidenceRes.Errors.Any(e => e.Contains("verifiedEvidence")),
        "VerifiedReadWrite without verifiedEvidence must be rejected.");

    string badStatePath = Path.Combine(badDir, "bad-state.json");
    File.WriteAllText(badStatePath, """
        {
          "schemaVersion": 1,
          "id": "Bad_Slug",
          "modelPrefixes": [],
          "displayName": "X",
          "maintainerTier": "official",
          "platforms": { "windows": false, "linux": false },
          "features": [
            { "id": "conservation", "platform": "macos", "state": "Guessed", "backend": "" }
          ]
        }
        """);
    ModelProfileValidationResult badStateRes = ModelProfileLoader.LoadAndValidateFile(badStatePath);
    Check(!badStateRes.IsValid && badStateRes.Errors.Count >= 6,
        "Profile with invalid slug/prefixes/tier/platforms/state must report multiple validation errors.");

    // Duplicate IDs across files
    string dupDir = Path.Combine(tempRoot, "dup-profiles");
    Directory.CreateDirectory(dupDir);
    const string validSample = """
        {
          "schemaVersion": 1,
          "id": "dup-model",
          "modelPrefixes": ["82XX"],
          "displayName": "Lenovo Test Model",
          "maintainerTier": "experimental",
          "platforms": { "windows": false, "linux": true },
          "features": [
            { "id": "conservation", "platform": "linux", "state": "UnverifiedWrite", "backend": "sysfs ideapad_acpi" }
          ]
        }
        """;
    File.WriteAllText(Path.Combine(dupDir, "a.json"), validSample);
    File.WriteAllText(Path.Combine(dupDir, "b.json"), validSample);
    IReadOnlyList<ModelProfileValidationResult> dupResults = ModelProfileLoader.ValidateDirectory(dupDir);
    Check(dupResults.Count == 2 && dupResults[0].IsValid && !dupResults[1].IsValid,
        "ValidateDirectory must reject duplicate profile IDs.");

    // 3. Synthetic Linux sysfs backend tests (full ThinkBook-like tree; colon-free names so tests run on Windows NTFS too)
    string fakeSys = Path.Combine(tempRoot, "fake-sys");
    WriteSysFile(fakeSys, "class/dmi/id/product_name", "21V0CTO1WW\n");
    WriteSysFile(fakeSys, "class/dmi/id/product_version", "ThinkBook 14 G9 AHP\n");
    WriteSysFile(fakeSys, "class/dmi/id/bios_version", "SQCN26WW\n");
    WriteSysFile(fakeSys, "bus/platform/drivers/ideapad_acpi/VPC2004_00/conservation_mode", "0\n");
    WriteSysFile(fakeSys, "bus/platform/drivers/ideapad_acpi/VPC2004_00/usb_charging", "1\n");
    WriteSysFile(fakeSys, "bus/platform/drivers/ideapad_acpi/VPC2004_00/fn_lock", "0\n");
    WriteSysFile(fakeSys, "class/power_supply/BAT0/capacity", "82\n");
    WriteSysFile(fakeSys, "class/power_supply/BAT0/status", "Discharging\n");
    WriteSysFile(fakeSys, "class/power_supply/BAT0/power_now", "11450000\n");
    WriteSysFile(fakeSys, "class/power_supply/BAT0/voltage_now", "15820000\n");
    WriteSysFile(fakeSys, "class/power_supply/BAT0/cycle_count", "14\n");
    WriteSysFile(fakeSys, "class/power_supply/BAT0/energy_full", "63200000\n");
    WriteSysFile(fakeSys, "class/power_supply/BAT0/energy_full_design", "64000000\n");
    WriteSysFile(fakeSys, "class/power_supply/BAT0/manufacturer", "Sunwoda\n");
    WriteSysFile(fakeSys, "class/power_supply/BAT0/model_name", "L25D4PE1\n");
    WriteSysFile(fakeSys, "class/power_supply/BAT0/technology", "Li-poly\n");
    WriteSysFile(fakeSys, "class/power_supply/AC0/online", "0\n");
    WriteSysFile(fakeSys, "firmware/acpi/platform_profile", "balanced\n");
    WriteSysFile(fakeSys, "firmware/acpi/platform_profile_choices", "low-power balanced performance\n");
    WriteSysFile(fakeSys, "class/leds/platform_kbd_backlight/brightness", "1\n");
    WriteSysFile(fakeSys, "class/leds/platform_kbd_backlight/max_brightness", "2\n");
    WriteSysFile(fakeSys, "class/backlight/amdgpu_bl0/brightness", "128\n");
    WriteSysFile(fakeSys, "class/backlight/amdgpu_bl0/max_brightness", "255\n");

    var linux = new LinuxHardwareBackend(fakeSys);
    LinuxHardwareStatus st = linux.ReadStatus();

    Check(st.Errors.Count == 0, "Synthetic Linux sysfs status must have zero errors.");
    Check(st.Discovery.ProductName == "21V0CTO1WW" && st.Discovery.BiosVersion == "SQCN26WW", "DMI discovery must read product and BIOS.");
    Check(st.Battery.Present && st.Battery.Percent == 82 && st.Battery.Status == "Discharging", "Battery capacity/status must parse.");
    Check(st.Battery.AcOnline == false, "AC online must read false.");
    Check(st.Battery.PowerWatts is double pw && Math.Abs(pw - 11.45) < 0.01, "power_now uW must convert to W.");
    Check(st.Battery.VoltageVolts is double vv && Math.Abs(vv - 15.82) < 0.01, "voltage_now uV must convert to V.");
    Check(st.Battery.FullChargeMwh == 63200 && st.Battery.DesignCapacityMwh == 64000, "energy_full uWh must convert to mWh.");
    Check(st.Battery.HealthPercent is double hp && Math.Abs(hp - 98.8) < 0.1, "Battery health percent must compute accurately.");
    Check(st.Battery.Manufacturer == "Sunwoda" && st.Battery.ModelName == "L25D4PE1", "Battery static strings must read.");
    Check(st.ConservationMode == false && st.AlwaysOnUsb == true && st.FnLock == false, "ideapad_acpi toggles must read cleanly.");
    Check(st.PlatformProfile == "balanced", "platform_profile must read cleanly.");
    Check(st.KeyboardBacklightLevel == 1 && st.KeyboardBacklightMax == 2, "kbd_backlight must read cleanly.");
    Check(st.BrightnessPercent == 50, "amdgpu_bl0 brightness 128/255 must round to 50%.");
    Check(st.Capabilities.Count == 7, "LinuxHardwareBackend must report all 7 capability entries.");

    // Write + readback tests on synthetic sysfs
    LinuxWriteResult wCons = linux.SetConservationMode(true);
    Check(wCons.Success && wCons.ReadbackValue == "1" && linux.ReadStatus().ConservationMode == true, "SetConservationMode(true) must write and verify readback.");
    LinuxWriteResult wUsb = linux.SetAlwaysOnUsb(false);
    Check(wUsb.Success && wUsb.ReadbackValue == "0" && linux.ReadStatus().AlwaysOnUsb == false, "SetAlwaysOnUsb(false) must write and verify readback.");
    LinuxWriteResult wFn = linux.SetFnLock(true);
    Check(wFn.Success && wFn.ReadbackValue == "1" && linux.ReadStatus().FnLock == true, "SetFnLock(true) must write and verify readback.");
    LinuxWriteResult wTherm = linux.SetThermalMode("battery");
    Check(wTherm.Success && wTherm.ReadbackValue == "low-power" && linux.ReadStatus().PlatformProfile == "low-power", "SetThermalMode(battery) must map to low-power.");
    LinuxWriteResult wThermBad = linux.SetThermalMode("turbo-invalid");
    Check(!wThermBad.Success, "Unsupported thermal profile must fail cleanly.");
    LinuxWriteResult wKbd = linux.SetKeyboardBacklight(2);
    Check(wKbd.Success && wKbd.ReadbackValue == "2" && linux.ReadStatus().KeyboardBacklightLevel == 2, "SetKeyboardBacklight(2) must verify readback.");
    Check(!linux.SetKeyboardBacklight(5).Success, "Out-of-range keyboard backlight level must fail.");
    LinuxWriteResult wBright = linux.SetBrightnessPercent(100);
    Check(wBright.Success && wBright.ReadbackValue == "255" && linux.ReadStatus().BrightnessPercent == 100, "SetBrightnessPercent(100) must write 255 and verify readback.");
    Check(!linux.SetBrightnessPercent(150).Success, "Out-of-range brightness percent must fail.");

    // 4. Empty sysfs tree: zero exceptions, honest UnsupportedOnHardware, no fake telemetry
    string emptySys = Path.Combine(tempRoot, "empty-sys");
    Directory.CreateDirectory(emptySys);
    var emptyLinux = new LinuxHardwareBackend(emptySys);
    LinuxHardwareStatus emptyStatus = emptyLinux.ReadStatus();
    Check(!emptyStatus.Battery.Present && emptyStatus.Battery.Percent is null && emptyStatus.Battery.PowerWatts is null,
        "Empty sysfs must not fabricate battery telemetry.");
    Check(emptyStatus.ConservationMode is null && emptyStatus.PlatformProfile is null && emptyStatus.BrightnessPercent is null,
        "Empty sysfs must report null for absent hardware nodes.");
    Check(emptyStatus.Capabilities.All(c => c.State == nameof(CoreCapabilityState.UnsupportedOnHardware)),
        "Empty sysfs must mark all capabilities as UnsupportedOnHardware.");
    Check(!emptyLinux.SetConservationMode(true).Success, "Writing missing conservation_mode must fail cleanly.");

    // 5. Linux CLI JSON output and validate-profiles command
    var originalOut = Console.Out;
    try
    {
        using (var sw = new StringWriter())
        {
            Console.SetOut(sw);
            int statusExit = OpenVantage.LinuxCli.Program.Main(["--sysfs", fakeSys, "status", "--json"]);
            Check(statusExit == 0, "LinuxCli status --json must exit 0.");
            using JsonDocument doc = JsonDocument.Parse(sw.ToString());
            Check(doc.RootElement.GetProperty("schemaVersion").GetInt32() == 1
                && doc.RootElement.GetProperty("platform").GetString() == "linux"
                && doc.RootElement.GetProperty("ok").GetBoolean(),
                "LinuxCli status --json must emit schemaVersion=1, platform=linux, ok=true.");
        }

        using (var sw = new StringWriter())
        {
            Console.SetOut(sw);
            int probeExit = OpenVantage.LinuxCli.Program.Main(["--sysfs", fakeSys, "probe", "--json"]);
            Check(probeExit == 0, "LinuxCli probe --json must exit 0.");
            using JsonDocument doc = JsonDocument.Parse(sw.ToString());
            Check(doc.RootElement.GetProperty("kind").GetString() == "linux-readonly-probe",
                "LinuxCli probe --json must emit linux-readonly-probe payload.");
        }

        using (var sw = new StringWriter())
        {
            Console.SetOut(sw);
            int valExit = OpenVantage.LinuxCli.Program.Main(["validate-profiles", profilesDir]);
            Check(valExit == 0, "LinuxCli validate-profiles must pass on shipped profiles/.");
        }
    }
    finally
    {
        Console.SetOut(originalOut);
    }

    Console.WriteLine($"PASS: {checks} cross-platform Core and Linux checks.");
    return 0;
}
finally
{
    try { Directory.Delete(tempRoot, recursive: true); } catch { }
}

static void WriteSysFile(string root, string relativePath, string content)
{
    string full = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
    string? dir = Path.GetDirectoryName(full);
    if (!string.IsNullOrEmpty(dir))
        Directory.CreateDirectory(dir);
    File.WriteAllText(full, content);
}

static string FindRepoRoot()
{
    string? dir = AppContext.BaseDirectory;
    while (!string.IsNullOrEmpty(dir))
    {
        if (File.Exists(Path.Combine(dir, "OpenVantage.csproj")))
            return dir;
        dir = Path.GetDirectoryName(dir);
    }
    return Directory.GetCurrentDirectory();
}
