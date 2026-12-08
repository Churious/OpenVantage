using OpenVantage;
using OpenVantage.Cli;
using OpenVantage.Hardware;
using OpenVantage.Localization;
using OpenVantage.State;
using OpenVantage.UI;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using DrawingBitmap = System.Drawing.Bitmap;
using DrawingColor = System.Drawing.Color;
using DrawingFont = System.Drawing.Font;
using DrawingFontStyle = System.Drawing.FontStyle;
using DrawingGraphics = System.Drawing.Graphics;
using DrawingGraphicsUnit = System.Drawing.GraphicsUnit;
using DrawingImageFormat = System.Drawing.Imaging.ImageFormat;
using DrawingInterpolationMode = System.Drawing.Drawing2D.InterpolationMode;
using DrawingPen = System.Drawing.Pen;
using DrawingPixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode;
using DrawingRectangle = System.Drawing.Rectangle;
using DrawingRectangleF = System.Drawing.RectangleF;
using DrawingSolidBrush = System.Drawing.SolidBrush;
using DrawingStringAlignment = System.Drawing.StringAlignment;
using DrawingStringFormat = System.Drawing.StringFormat;
using DrawingTextRenderingHint = System.Drawing.Text.TextRenderingHint;
using MediaColor = System.Windows.Media.Color;
using MediaFontFamily = System.Windows.Media.FontFamily;
using MediaPixelFormats = System.Windows.Media.PixelFormats;
using MediaSolidColorBrush = System.Windows.Media.SolidColorBrush;
using WpfApplication = System.Windows.Application;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;
using WpfSize = System.Windows.Size;

string? renderPreviewsDir = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i].Equals("--render-previews", StringComparison.OrdinalIgnoreCase))
    {
        if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
            throw new ArgumentException("Usage: HardwareVerificationChecks.exe [--render-previews <outputDir>]");
        renderPreviewsDir = args[++i];
    }
}

var root = Path.Combine(Path.GetTempPath(), "OpenVantageVerificationChecks", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
int passed = 0;

void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    passed++;
}

static bool ContainsEmoji(string text)
{
    foreach (Rune rune in text.EnumerateRunes())
    {
        int cp = rune.Value;
        if ((cp >= 0x1F000 && cp <= 0x1FAFF)
            || (cp >= 0x2600 && cp <= 0x27BF)
            || (cp >= 0x2300 && cp <= 0x23FF)
            || cp == 0xFE0F
            || cp == 0x200D)
        {
            return true;
        }
    }
    return false;
}

try
{
    // ==================== EXISTING 132+ HARDWARE-FREE CHECKS (PRESERVED) ====================

    // Run.Text defaults to TwoWay, which throws during InitializeComponent for read-only AppState properties.
    bool HasExplicitOneWay(string binding) => Regex.IsMatch(binding, @"(?:^\{Binding\s+|,)\s*Mode\s*=\s*OneWay\s*(?:,|\})");
    Check(!HasExplicitOneWay("{Binding RamUsedGB, StringFormat={}{0:F1}}"), "The XAML guard must reject the original Run.Text crash binding.");
    Check(!HasExplicitOneWay("{Binding RamUsedGB, Mode=TwoWay}"), "The XAML guard must reject explicit TwoWay display bindings.");
    Check(HasExplicitOneWay("{Binding RamUsedGB, Mode=OneWay, StringFormat={}{0:F1}}"), "The XAML guard must accept explicit OneWay display bindings.");
    Check(HasExplicitOneWay("{Binding Mode=OneWay, Path=RamUsedGB}"), "The XAML guard must accept Mode before Path.");

    // Emoji detector self-check (must catch emojis without flagging Segoe Fluent Icons PUA glyphs or Korean text).
    Check(ContainsEmoji("Battery \U0001F50B status"), "Emoji audit guard must detect supplementary-plane emoji.");
    Check(ContainsEmoji("Warning \u26A0 text"), "Emoji audit guard must detect BMP symbol emoji.");
    Check(!ContainsEmoji("배터리 82% · \uEBA5 · 2880 × 1800"), "Emoji audit guard must allow Korean text, standard punctuation, and Segoe Fluent Icons PUA glyphs.");

    var sourceDirectory = new DirectoryInfo(AppContext.BaseDirectory);
    while (sourceDirectory is not null && !File.Exists(Path.Combine(sourceDirectory.FullName, "OpenVantage.csproj")))
        sourceDirectory = sourceDirectory.Parent;
    Check(sourceDirectory is not null, "XAML regression checks must run from a build inside the source tree.");

    // App icon asset verification (multi-size PNG-encoded ICO + transparent 512x512 master PNG).
    string appIcoPath = Path.Combine(sourceDirectory!.FullName, "Assets", "OpenVantage.ico");
    string appPngPath = Path.Combine(sourceDirectory!.FullName, "Assets", "OpenVantage.png");
    Check(File.Exists(appIcoPath), "Assets/OpenVantage.ico must exist.");
    Check(File.Exists(appPngPath), "Assets/OpenVantage.png must exist.");
    {
        byte[] icoBytes = File.ReadAllBytes(appIcoPath);
        Check(icoBytes.Length > 64, "Assets/OpenVantage.ico must not be empty.");
        ushort icoReserved = BitConverter.ToUInt16(icoBytes, 0);
        ushort icoType = BitConverter.ToUInt16(icoBytes, 2);
        ushort icoCount = BitConverter.ToUInt16(icoBytes, 4);
        Check(icoReserved == 0 && icoType == 1, "Assets/OpenVantage.ico must have a valid Windows ICO header.");
        Check(icoCount >= 6, $"Assets/OpenVantage.ico must contain at least 6 resolutions, got {icoCount}.");
        var icoSizes = new HashSet<int>();
        for (int i = 0; i < icoCount; i++)
        {
            int entryOffset = 6 + i * 16;
            int width = icoBytes[entryOffset] == 0 ? 256 : icoBytes[entryOffset];
            icoSizes.Add(width);
        }
        Check(icoSizes.Contains(16) && icoSizes.Contains(32) && icoSizes.Contains(256), "Assets/OpenVantage.ico must include 16px, 32px, and 256px frames.");

        using var masterPng = new DrawingBitmap(appPngPath);
        Check(masterPng.Width == 512 && masterPng.Height == 512, $"Assets/OpenVantage.png must be 512x512, got {masterPng.Width}x{masterPng.Height}.");
        Check(masterPng.GetPixel(0, 0).A == 0 && masterPng.GetPixel(511, 0).A == 0 && masterPng.GetPixel(0, 511).A == 0 && masterPng.GetPixel(511, 511).A == 0,
            "Assets/OpenVantage.png must have transparent exterior corners.");
        Check(masterPng.GetPixel(256, 256).A == 255, "Assets/OpenVantage.png center must be opaque.");
    }

    // Verified EnergyDrv BNMC (Night Charge) & KBLA/KBLR (Backlight Auto-Dim / Reserve) parsers.
    {
        var ncOff = EnergyDrv.ParseNightCharge(0x00000011u, 0x00000001u);
        Check(ncOff.Supported && !ncOff.Enabled, "BNMC cap=0x11 state=0x01 must parse as supported + disabled.");
        var ncOn = EnergyDrv.ParseNightCharge(0x00000011u, 0x00000011u);
        Check(ncOn.Supported && ncOn.Enabled, "BNMC cap=0x11 state=0x11 must parse as supported + enabled.");
        var ncUnsup = EnergyDrv.ParseNightCharge(0x00000000u, 0x00000011u);
        Check(!ncUnsup.Supported && !ncUnsup.Enabled, "BNMC cap=0x00 must parse as unsupported.");

        var kblOff = EnergyDrv.ParseBacklightToggle(0x00000003u, 0x00000001u);
        Check(kblOff.Supported && !kblOff.Enabled, "KBLA/KBLR cap=3 state=1 must parse as supported + disabled.");
        var kblOn = EnergyDrv.ParseBacklightToggle(0x00000003u, 0x00000003u);
        Check(kblOn.Supported && kblOn.Enabled, "KBLA/KBLR cap=3 state=3 must parse as supported + enabled.");
        var kblUnsup = EnergyDrv.ParseBacklightToggle(0x00000001u, 0x00000003u);
        Check(!kblUnsup.Supported && !kblUnsup.Enabled, "KBLA/KBLR cap!=3 must parse as unsupported.");
    }

    foreach (var window in new[] { "DesktopWidgetWindow.xaml", "TaskbarMonitorWindow.xaml", "FlyoutWindow.xaml", "MainWindow.xaml" })
    {
        string xamlPath = Path.Combine(sourceDirectory!.FullName, window);
        string rawXaml = File.ReadAllText(xamlPath);
        Check(!ContainsEmoji(rawXaml), $"{window} must not contain emojis.");

        var document = XDocument.Load(xamlPath, LoadOptions.SetLineInfo);
        var bindings = document.Descendants().Attributes()
            .Where(attribute => attribute.Value.TrimStart().StartsWith("{Binding", StringComparison.Ordinal)).ToArray();
        Check(bindings.Length > 0, $"{window} must contain display bindings for the audit.");
        foreach (var binding in bindings)
            Check(HasExplicitOneWay(binding.Value), $"{window}: {binding.Parent!.Name.LocalName}.{binding.Name.LocalName} must explicitly use Mode=OneWay: {binding.Value}");
        foreach (var binding in document.Descendants().Where(element => element.Name.LocalName is "Binding" or "MultiBinding" or "PriorityBinding"))
            Check((string?)binding.Attribute("Mode") == "OneWay", $"{window}: element-form {binding.Name.LocalName} must explicitly use Mode=OneWay.");

        // Ensure zero unsafe <Run> bindings exist in any window XAML.
        var unsafeRuns = document.Descendants()
            .Where(element => element.Name.LocalName == "Run")
            .Where(run => run.Attributes().Any(a => a.Value.TrimStart().StartsWith("{Binding", StringComparison.Ordinal) && !HasExplicitOneWay(a.Value))
                || run.Descendants().Any(d => d.Name.LocalName is "Binding" or "MultiBinding" or "PriorityBinding" && (string?)d.Attribute("Mode") != "OneWay"))
            .ToArray();
        Check(unsafeRuns.Length == 0, $"{window} must have zero unsafe <Run> bindings.");
    }

    Check(WindowChrome.ClampTrayTooltip(new string('x', 80)).Length == 63, "Tray tooltip must stay within NotifyIcon's 63 character limit.");
    var legacyAutomation = JsonSerializer.Deserialize<AutomationSettings>("""{"Ac":{"Enabled":true,"RefreshRate":60,"PowerMode":1,"BacklightLevel":1},"Battery":{"Enabled":false,"RefreshRate":null,"PowerMode":null,"BacklightLevel":null}}""")!;
    Check(legacyAutomation.Ac.ThermalMode is null && legacyAutomation.Battery.ThermalMode is null,
        "Legacy automation settings must deserialize with no thermal mode selected.");
    var thermalAutomation = new AutomationSettings(new(true, null, null, null, LenovoThermalMode.BatterySaving), new(false, null, null, null));
    var thermalAutomationRoundTrip = JsonSerializer.Deserialize<AutomationSettings>(JsonSerializer.Serialize(thermalAutomation))!;
    Check(thermalAutomationRoundTrip.Ac.ThermalMode == LenovoThermalMode.BatterySaving,
        "Automation settings must round-trip the thermal mode.");
    Check(VantageServiceControl.BuildDisableCommand() == "/c sc.exe stop LenovoVantageService & sc.exe config LenovoVantageService start= disabled",
        "Vantage disable command must use the exact stop and disable command sequence.");
    Check(VantageServiceControl.BuildEnableCommand() == "/c sc.exe config LenovoVantageService start= auto & sc.exe start LenovoVantageService",
        "Vantage enable command must use the exact enable and start command sequence.");

    int OpaqueTopPixels(DrawingBitmap bitmap)
    {
        int count = 0;
        for (int y = 0; y < 26; y++)
            for (int x = 0; x < 32; x++)
                if (bitmap.GetPixel(x, y).A > 0) count++;
        return count;
    }
    foreach (var (showPercent, percent, loaded, dark, label) in new[]
    {
        (true, 82d, true, false, "82% light"),
        (true, 82d, true, true, "82% dark"),
        (true, 100d, true, false, "100%"),
        (false, 0d, false, false, "default")
    })
    {
        using var bitmap = App.RenderTrayIconBitmap(showPercent, percent, loaded, charging: false, conservation: false, darkTaskbar: dark);
        Check(bitmap.Width == 32 && bitmap.Height == 32 && OpaqueTopPixels(bitmap) > 120, $"Tray icon must have visible 32x32 coverage for {label}.");
    }
    var clampedWidget = WindowChrome.ClampWindowPosition(-20, 900, 272, 180, 0, 0, 1920, 1080);
    Check(clampedWidget.Left == 0 && clampedWidget.Top == 900, "Widget coordinates must clamp within the work area.");

    HardwareVerificationService Service(string name, Func<HardwareVerificationRead> read, Action<long> write) =>
        new(Path.Combine(root, name + ".jsonl"), new Dictionary<string, HardwareVerificationAdapter>
        {
            ["mock"] = new(read, (value, _) => (value == 0 ? 1 : 0, value == 0 ? "on" : "off"), write, value => value == 0 ? "off" : "on")
        });

    long state = 0;
    int writes = 0;
    var standard = Service("standard", () => new(true, state, state == 0 ? "off" : "on"), value => { writes++; state = value; });
    var plan = standard.Prepare("mock");
    Check(plan.Status == HardwareVerificationStatus.Ready && state == 0 && writes == 0, "Prepare must only read hardware.");
    var skipped = await standard.ExecuteAsync(plan, approved: false);
    Check(skipped.Status == HardwareVerificationStatus.Skipped && writes == 0, "Declined approval must not write.");
    plan = standard.Prepare("mock");
    var pass = await standard.ExecuteAsync(plan, approved: true);
    Check(pass.Status == HardwareVerificationStatus.Pass && state == 0 && pass.Restored == "off", "Pass requires write readback and restoration.");

    state = 0;
    var changedSincePriorTest = Service("dynamic-baseline", () => new(true, state, state == 0 ? "off" : "on"), value => state = value);
    var oldPlan = changedSincePriorTest.Prepare("mock");
    state = 1;
    var freshPlan = changedSincePriorTest.Prepare("mock");
    Check(freshPlan.Status == HardwareVerificationStatus.Ready && freshPlan.Original == 1 && freshPlan.Requested == 0,
        "A new test must use its freshly read baseline, not the previous test's state.");
    var dynamicPass = await changedSincePriorTest.ExecuteAsync(freshPlan, approved: true);
    Check(dynamicPass.Status == HardwareVerificationStatus.Pass && state == 1, "Dynamic baseline must be restored after verification.");

    state = 0;
    int driftWrites = 0;
    var drift = Service("prewrite-drift", () => new(true, state, state.ToString()), value => { driftWrites++; state = value; });
    var driftPlan = drift.Prepare("mock");
    state = 1;
    var driftResult = await drift.ExecuteAsync(driftPlan, approved: true);
    Check(driftResult.Status == HardwareVerificationStatus.Skipped && driftWrites == 0, "State drift between prepare and write must skip this test without a write.");

    string guard = "native-resolution";
    var contextDrift = new HardwareVerificationService(Path.Combine(root, "context-drift.jsonl"), new Dictionary<string, HardwareVerificationAdapter>
    {
        ["mock"] = new(() => new(true, 60, "60 Hz", guard), (_, _) => (48, "48 Hz"), _ => throw new InvalidOperationException("Context drift must block writes."), x => $"{x} Hz")
    });
    var contextPlan = contextDrift.Prepare("mock");
    guard = "other-resolution";
    var contextResult = await contextDrift.ExecuteAsync(contextPlan, approved: true);
    Check(contextResult.Status == HardwareVerificationStatus.Skipped, "Display context drift must skip this test without a write.");

    int blockedWrites = 0;
    var blockedPolicy = new HardwareVerificationService(Path.Combine(root, "blocked-policy.jsonl"), new Dictionary<string, HardwareVerificationAdapter>
    {
        ["rapid"] = new(() => new(true, 0, "Off; AC=Battery; Conservation=Off", "AC=false", "AC power is not connected."), (value, _) => (1 - value, "On"), _ => blockedWrites++, x => x == 0 ? "Off" : "On")
    });
    var blockedPlan = blockedPolicy.Prepare("rapid");
    var blockedResult = await blockedPolicy.ExecuteAsync(blockedPlan, approved: true);
    Check(blockedResult.Status == HardwareVerificationStatus.Skipped && blockedResult.Requested == "On" && blockedWrites == 0,
        "A blocked Rapid Charge plan must record its candidate but never write.");

    var brightnessMinimum = HardwareVerificationService.SelectBrightnessTarget(0, Enumerable.Range(0, 101).Select(x => (long)x).ToArray());
    var brightnessMaximum = HardwareVerificationService.SelectBrightnessTarget(100, Enumerable.Range(0, 101).Select(x => (long)x).ToArray());
    Check(brightnessMinimum.Value == 1 && brightnessMaximum.Value == 99, "Brightness alternate selection must stay in range at both boundaries.");
    var noBrightnessAlternate = HardwareVerificationService.SelectBrightnessTarget(50, [50, 60, 70]);
    Check(noBrightnessAlternate.Value == 50, "Brightness selection must skip when no supported level is within five points.");
    var noRefreshAlternate = HardwareVerificationService.SelectNearestAlternate(60, [60], x => $"{x}Hz");
    Check(noRefreshAlternate.Value == 60, "Refresh selection must skip if only the current supported rate exists.");

    var nearestBacklight = HardwareVerificationService.SelectNearestAlternate(2, [0, 1, 2], x => x.ToString());
    Check(nearestBacklight.Value == 1, "Backlight must choose the nearest other capability-reported level.");

    bool fnLock = false;
    var fnLockVerification = new HardwareVerificationService(Path.Combine(root, "fnlock.jsonl"), new Dictionary<string, HardwareVerificationAdapter>
    {
        ["fnlock"] = new(() => new(true, fnLock ? 1 : 0, fnLock ? "On (raw 0xCFD0)" : "Off (raw 0xCBD0)", "supported"), (value, _) => (1 - value, value == 0 ? "On" : "Off"), value => fnLock = value != 0, value => value != 0 ? "On" : "Off")
    });
    var fnLockPlan = fnLockVerification.Prepare("fnlock");
    var fnLockResult = await fnLockVerification.ExecuteAsync(fnLockPlan, approved: true);
    Check(fnLockResult.Status == HardwareVerificationStatus.Pass && !fnLock && fnLockResult.Observed == "On (raw 0xCFD0)" && fnLockResult.Restored == "Off (raw 0xCBD0)",
        "Fn Lock mock verification must read back the temporary state and restore the dynamic baseline.");
    var fnLockOffBits = EnergyDrv.ParseFnLockState(0x0000CBD0);
    var fnLockOnBits = EnergyDrv.ParseFnLockState(0x0000CFD0);
    Check(fnLockOffBits.Supported && !fnLockOffBits.Enabled && fnLockOnBits.Supported && fnLockOnBits.Enabled,
        "Fn Lock parser must use Lenovo's observed capability bit 9 and state bit 10.");
    Check(!EnergyDrv.ParseFnLockState(0).Supported, "Fn Lock capability marker absence must be distinguishable as unsupported.");
    var usbEnabled = EnergyDrv.ParseAlwaysOnUsbState(0x0000CBD0);
    var usbDisabled = EnergyDrv.ParseAlwaysOnUsbState(0x0000CB50);
    var usbUnsupported = EnergyDrv.ParseAlwaysOnUsbState(0x0000CB00);
    Check(usbEnabled.Supported && usbEnabled.Enabled, "Always-On USB parser must use bits 6 and 7 for supported/enabled.");
    Check(usbDisabled.Supported && !usbDisabled.Enabled, "Always-On USB parser must report supported but disabled when bit 7 is clear.");
    Check(!usbUnsupported.Supported && !usbUnsupported.Enabled, "Always-On USB parser must report unsupported when capability bit 6 is clear.");
    uint usbRaw = 0x0000CBD0;
    var usbVerification = new HardwareVerificationService(Path.Combine(root, "usb.jsonl"), new Dictionary<string, HardwareVerificationAdapter>
    {
        ["usb"] = new(() => { var reading = EnergyDrv.ParseAlwaysOnUsbState(usbRaw); return new(reading.Supported, reading.Enabled ? 1 : 0, $"{(reading.Enabled ? "Enabled" : "Disabled")} (raw 0x{reading.Raw:X8})", "supported"); },
            (value, _) => (value == 0 ? 1 : 0, value == 0 ? "Enabled" : "Disabled"),
            value => usbRaw = value != 0 ? 0x0000CBD0u : 0x0000CB50u,
            value => value != 0 ? "Enabled" : "Disabled")
    });
    var usbPlan = usbVerification.Prepare("usb");
    var usbResult = await usbVerification.ExecuteAsync(usbPlan, approved: true);
    Check(usbResult.Status == HardwareVerificationStatus.Pass && usbRaw == 0x0000CBD0
        && usbResult.Observed == "Disabled (raw 0x0000CB50)" && usbResult.Restored == "Enabled (raw 0x0000CBD0)",
        "Always-On USB mock verification must confirm Enabled to Disabled readback and restore Enabled baseline.");
    Check(HardwareVerificationService.IsTargetIdentity("LENOVO", "21V0", "SQCN27WW"), "Target identity must allow a newer non-empty Lenovo 21V0 BIOS.");
    Check(!HardwareVerificationService.IsTargetIdentity("LENOVO", "21V1", "SQCN27WW"), "Target identity must reject a non-21V0 model.");
    Check(!HardwareVerificationService.IsTargetIdentity("LENOVO", "21V0", ""), "Target identity must require a non-empty BIOS version.");
    Check(TouchpadControl.ParseEnabledState(0), "Windows PnP ConfigManagerErrorCode zero must report the touchpad enabled.");
    Check(!TouchpadControl.ParseEnabledState(22), "Windows PnP ConfigManagerErrorCode 22 must report the touchpad disabled.");
    bool unexpectedTouchpadState = false;
    try { _ = TouchpadControl.ParseEnabledState(10); } catch (InvalidOperationException) { unexpectedTouchpadState = true; }
    Check(unexpectedTouchpadState, "Unexpected touchpad PnP error codes must not be reported as disabled.");
    Check(ThermalModeControl.ParseRawSetting(0) == LenovoThermalMode.Intelligent, "Thermal raw 0 must map to Intelligent.");
    Check(ThermalModeControl.ParseRawSetting(1) == LenovoThermalMode.BatterySaving, "Thermal raw 1 must map to Battery Saving.");
    Check(ThermalModeControl.ParseRawSetting(3) == LenovoThermalMode.ExtremePerformance, "Thermal raw 3 must map to Extreme Performance.");
    Check(ThermalModeControl.ParseRawSetting(4) is null, "Unknown thermal settings must not be guessed.");
    Check(ThermalModeControl.ControlCodeFor(LenovoThermalMode.Intelligent) == 163
        && ThermalModeControl.ControlCodeFor(LenovoThermalMode.BatterySaving) == 164
        && ThermalModeControl.ControlCodeFor(LenovoThermalMode.ExtremePerformance) == 165, "Thermal modes must map to verified dispatcher control codes.");
    long thermalState = (long)LenovoThermalMode.Intelligent;
    var thermalMock = new HardwareVerificationService(Path.Combine(root, "thermal.jsonl"), new Dictionary<string, HardwareVerificationAdapter>
    {
        ["thermal"] = new(() => new(true, thermalState, ((LenovoThermalMode)thermalState).ToString(), "thermal", Alternatives: [1, 2, 3]),
            (value, alternatives) => HardwareVerificationService.SelectNearestAlternate(value, alternatives, x => ((LenovoThermalMode)x).ToString()),
            value => thermalState = value,
            value => ((LenovoThermalMode)value).ToString())
    });
    var thermalPlan = thermalMock.Prepare("thermal");
    var thermalResult = await thermalMock.ExecuteAsync(thermalPlan, approved: true);
    Check(thermalResult.Status == HardwareVerificationStatus.Pass && thermalState == 1
        && thermalResult.Observed == "BatterySaving" && thermalResult.Restored == "Intelligent",
        $"Thermal mock verification must read back the alternate and restore the original mode (status={thermalResult.Status}, state={thermalState}, observed={thermalResult.Observed}, restored={thermalResult.Restored}, message={thermalResult.Message}).");

    var unsupported = Service("unsupported", () => new(false, 0, "not supported"), _ => throw new InvalidOperationException("Unsupported adapter was written."));
    plan = unsupported.Prepare("mock");
    var unsupportedResult = await unsupported.ExecuteAsync(plan, approved: true);
    Check(unsupportedResult.Status == HardwareVerificationStatus.Unsupported, "Unsupported capability must stay write-free.");

    int reads = 0;
    var unreadable = Service("unreadable", () => { reads++; throw new IOException("mock read failure"); }, _ => throw new InvalidOperationException("Unreadable adapter was written."));
    plan = unreadable.Prepare("mock");
    var unreadableResult = await unreadable.ExecuteAsync(plan, approved: true);
    Check(unreadableResult.Status == HardwareVerificationStatus.Inconclusive && reads == 1, "Initial read failure must prevent writes.");

    state = 0;
    var mismatch = Service("mismatch", () => new(true, state, state.ToString()), value => { if (value == 0) state = 0; });
    plan = mismatch.Prepare("mock");
    var mismatchResult = await mismatch.ExecuteAsync(plan, approved: true);
    Check(mismatchResult.Status == HardwareVerificationStatus.Fail && mismatchResult.Observed == "0" && mismatchResult.Restored == "0", "A no-change write must fail while recording post-write and restored baseline readbacks.");

    state = 0;
    var rejectedUnchanged = Service("rejected-unchanged", () => new(true, state, state.ToString()), value =>
    {
        if (value != 0) throw new InvalidOperationException("mock setter reported state did not change");
        state = value;
    });
    plan = rejectedUnchanged.Prepare("mock");
    var rejectedUnchangedResult = await rejectedUnchanged.ExecuteAsync(plan, approved: true);
    Check(rejectedUnchangedResult.Status == HardwareVerificationStatus.Fail && rejectedUnchangedResult.Observed == "0" && rejectedUnchangedResult.Restored == "0",
        "A setter-reported no-change failure must still record safe post-failure and restoration readbacks.");

    state = 0;
    var restoreFailure = Service("restore-failure", () => new(true, state, state.ToString()), value => { if (value != 0) state = value; });
    plan = restoreFailure.Prepare("mock");
    var restoreResult = await restoreFailure.ExecuteAsync(plan, approved: true);
    Check(restoreResult.Status == HardwareVerificationStatus.Fail && restoreResult.Message.Contains("CRITICAL"), "Failed restoration must be a critical failure.");

    // ==================== EXPANDED CHECKS: AppLogger ====================
    {
        string logPath = Path.Combine(root, "logger", "app.log");
        var logger = new AppLogger(logPath, TimeSpan.FromSeconds(30));

        // Structured format ([Info], [Error], component, message, exception)
        logger.Info("AppInit", "Startup sequence ok");
        logger.Error("EnergyDrv", "IOCTL read failed", new InvalidOperationException("device busy"));
        string[] lines = File.ReadAllLines(logPath);
        Check(lines.Length == 2, "AppLogger must write one structured line per entry.");
        Check(lines[0].Contains(" [Info] [AppInit] Startup sequence ok", StringComparison.Ordinal),
            "AppLogger Info entry must contain level, component, and message.");
        Check(DateTimeOffset.TryParse(lines[0].Split(' ')[0], out _),
            "AppLogger entry must begin with a parseable ISO-8601 timestamp.");
        Check(lines[1].Contains(" [Error] [EnergyDrv] IOCTL read failed | InvalidOperationException: device busy |", StringComparison.Ordinal),
            "AppLogger Error entry must include exception type and message.");

        // PII redaction
        string redactedPath = AppLogger.Sanitize(@"C:\Users\alice\file.txt");
        Check(redactedPath == @"C:\Users\<user>\file.txt", $"AppLogger.Sanitize must redact user profile paths (got '{redactedPath}').");
        string redactedSerial = AppLogger.Sanitize("Serial Number: PF4ABCD123");
        Check(!redactedSerial.Contains("PF4ABCD123", StringComparison.OrdinalIgnoreCase) && redactedSerial.Contains("[redacted]", StringComparison.Ordinal),
            $"AppLogger.Sanitize must redact serial numbers (got '{redactedSerial}').");
        const string sampleGuid = "12345678-1234-4123-8123-123456789abc";
        string redactedGuid = AppLogger.Sanitize($"Device {sampleGuid} ready");
        Check(!redactedGuid.Contains(sampleGuid, StringComparison.OrdinalIgnoreCase) && redactedGuid.Contains("[redacted-id]", StringComparison.Ordinal),
            $"AppLogger.Sanitize must redact bare GUIDs (got '{redactedGuid}').");

        // Duplicate-error spam suppression within window & flushed suppressed count
        string spamPath = Path.Combine(root, "logger", "spam.log");
        var spamLogger = new AppLogger(spamPath, TimeSpan.FromSeconds(30));
        spamLogger.Error("Sensor", "Timeout reading WMI");
        spamLogger.Error("Sensor", "Timeout reading WMI");
        spamLogger.Error("Sensor", "Timeout reading WMI");
        spamLogger.Error("Sensor", "Timeout reading WMI");
        Check(File.ReadAllLines(spamPath).Length == 1, "Duplicate errors inside suppression window must be suppressed.");
        spamLogger.Info("Sensor", "Recovered");
        string[] spamLines = File.ReadAllLines(spamPath);
        Check(spamLines.Length == 3, $"Flushing suppressed duplicates must emit summary plus next entry (got {spamLines.Length}).");
        Check(spamLines[1].Contains("(suppressed 3 duplicate entries)", StringComparison.Ordinal),
            $"Suppressed duplicate summary must report exact suppressed count (got '{spamLines[1]}').");
        Check(spamLines[2].Contains("[Info] [Sensor] Recovered", StringComparison.Ordinal),
            "Subsequent non-error entry must appear after flushed suppression summary.");

        // Log rotation when exceeding 1 MB -> app.log.1
        string rotatePath = Path.Combine(root, "logger", "rotate.log");
        Directory.CreateDirectory(Path.GetDirectoryName(rotatePath)!);
        File.WriteAllText(rotatePath, new string('A', 1024 * 1024 + 64), new UTF8Encoding(false));
        var rotateLogger = new AppLogger(rotatePath);
        rotateLogger.Info("Rotation", "Post-rotation entry");
        string rotatedBackup = rotatePath + ".1";
        Check(File.Exists(rotatedBackup), "AppLogger must rotate oversized log file (>1 MB) to app.log.1.");
        Check(new FileInfo(rotatedBackup).Length >= 1024 * 1024, "Rotated backup app.log.1 must retain prior oversized content.");
        string freshContent = File.ReadAllText(rotatePath);
        Check(freshContent.Contains("[Info] [Rotation] Post-rotation entry", StringComparison.Ordinal) && freshContent.Length < 1024,
            "Fresh log file after rotation must contain only the new entry.");

        // ExportDiagnostics writes valid sanitized report without throwing
        string diagPath = Path.Combine(root, "logger", "diagnostics.txt");
        logger.ExportDiagnostics(diagPath, $@"Profile: C:\Users\alice\file.txt | Serial: PF4ABCD123 | Id: {sampleGuid}");
        Check(File.Exists(diagPath), "ExportDiagnostics must write the diagnostics report file.");
        string diagText = File.ReadAllText(diagPath);
        Check(diagText.Contains("OpenVantage diagnostics", StringComparison.Ordinal)
            && diagText.Contains(@"C:\Users\<user>\file.txt", StringComparison.Ordinal)
            && diagText.Contains("[redacted-id]", StringComparison.Ordinal)
            && !diagText.Contains("alice", StringComparison.OrdinalIgnoreCase)
            && !diagText.Contains("PF4ABCD123", StringComparison.OrdinalIgnoreCase)
            && !diagText.Contains(sampleGuid, StringComparison.OrdinalIgnoreCase),
            "ExportDiagnostics must sanitize paths, serials, and GUIDs in the exported report.");

        // Invalid log path must never throw
        string blockingFile = Path.Combine(root, "logger", "not-a-dir");
        File.WriteAllText(blockingFile, "lock");
        var badLogger = new AppLogger(Path.Combine(blockingFile, "nested", "app.log"));
        bool threwOnInvalidPath = false;
        try
        {
            badLogger.Info("Invalid", "Should never throw");
            badLogger.Error("Invalid", "Should never throw", new IOException("simulated"));
            badLogger.ExportDiagnostics(Path.Combine(blockingFile, "nested", "diag.txt"), "summary");
        }
        catch { threwOnInvalidPath = true; }
        Check(!threwOnInvalidPath, "AppLogger write and ExportDiagnostics must never throw on invalid file paths.");
    }

    // ==================== EXPANDED CHECKS: CapabilityRegistry ====================
    {
        FeatureObservation[] sampleObservations =
        [
            new(FeatureIds.ConservationMode, "Conservation Mode", "EnergyDrv", "GBMD bit 5", true, true, true, true),
            new(FeatureIds.RapidCharge, "Rapid Charge", "EnergyDrv", "GBMD bit 2", true, true, true, false, "rapid"),
            new(FeatureIds.Touchpad, "Touchpad", "cfgmgr32", "HID PnP", true, true, false, false),
            new(FeatureIds.AdapterPower, "Adapter Power", "None", "Unsupported on 21V0", true, false, false, false),
            new(FeatureIds.BatteryDetails, "Battery Details", "BatteryWmi", "Not yet observed", false, false, false, false),
            new(FeatureIds.Camera, "Camera", "EnergyDrv", "Read-only camera", true, true, false, false)
        ];

        // Target identity (21V0): evaluate VerifiedWrite, UnverifiedWrite, ReadOnly, Unsupported, Unknown, plus TransientFailure
        var targetRegistry = new CapabilityRegistry();
        foreach (var cap in CapabilityRegistry.EvaluateModelScoped(isTargetIdentity: true, sampleObservations))
            targetRegistry.Update(cap);
        targetRegistry.Update(targetRegistry.Get(FeatureIds.Camera)! with { State = FeatureSupportState.TransientFailure, Detail = "Simulated WMI timeout" });

        Check(targetRegistry.Get(FeatureIds.ConservationMode)?.State == FeatureSupportState.VerifiedWrite,
            "Verified writable feature on target identity must resolve to VerifiedWrite.");
        Check(targetRegistry.Get(FeatureIds.RapidCharge)?.State == FeatureSupportState.UnverifiedWrite,
            "Unverified writable feature on target identity must resolve to UnverifiedWrite.");
        Check(targetRegistry.Get(FeatureIds.Touchpad)?.State == FeatureSupportState.ReadOnly,
            "Supported non-writable feature must resolve to ReadOnly.");
        Check(targetRegistry.Get(FeatureIds.AdapterPower)?.State == FeatureSupportState.Unsupported,
            "Observed unsupported feature must resolve to Unsupported.");
        Check(targetRegistry.Get(FeatureIds.BatteryDetails)?.State == FeatureSupportState.Unknown,
            "Unobserved feature must resolve to Unknown.");
        Check(targetRegistry.Get(FeatureIds.Camera)?.State == FeatureSupportState.TransientFailure,
            "TransientFailure state must be representable in CapabilityRegistry.");

        var distinctStates = targetRegistry.Snapshot().Values.Select(c => c.State).Distinct().ToHashSet();
        Check(distinctStates.Count == 6, $"CapabilityRegistry must cover all 6 FeatureSupportState values (got {distinctStates.Count}).");

        // CanWrite & IsVisibleReadOnly semantics
        Check(targetRegistry.CanWrite(FeatureIds.ConservationMode), "CanWrite must be true for VerifiedWrite.");
        Check(!targetRegistry.CanWrite(FeatureIds.RapidCharge), "CanWrite must be false for UnverifiedWrite.");
        Check(!targetRegistry.CanWrite(FeatureIds.Touchpad), "CanWrite must be false for ReadOnly.");
        Check(!targetRegistry.CanWrite(FeatureIds.AdapterPower), "CanWrite must be false for Unsupported.");
        Check(!targetRegistry.CanWrite(FeatureIds.BatteryDetails), "CanWrite must be false for Unknown.");
        Check(!targetRegistry.CanWrite(FeatureIds.Camera), "CanWrite must be false for TransientFailure.");

        Check(targetRegistry.IsVisibleReadOnly(FeatureIds.ConservationMode), "IsVisibleReadOnly must be true for VerifiedWrite.");
        Check(targetRegistry.IsVisibleReadOnly(FeatureIds.Touchpad), "IsVisibleReadOnly must be true for ReadOnly.");
        Check(!targetRegistry.IsVisibleReadOnly(FeatureIds.AdapterPower), "IsVisibleReadOnly must be false for Unsupported.");
        Check(!targetRegistry.IsVisibleReadOnly(FeatureIds.BatteryDetails), "IsVisibleReadOnly must be false for Unknown.");
        Check(!targetRegistry.IsVisibleReadOnly(FeatureIds.RapidCharge), "IsVisibleReadOnly must be false for UnverifiedWrite.");
        Check(!targetRegistry.IsVisibleReadOnly(FeatureIds.Camera), "IsVisibleReadOnly must be false for TransientFailure.");

        // Non-target model must NEVER receive VerifiedWrite
        var nonTargetRegistry = new CapabilityRegistry();
        foreach (var cap in CapabilityRegistry.EvaluateModelScoped(isTargetIdentity: false, sampleObservations))
            nonTargetRegistry.Update(cap);
        Check(nonTargetRegistry.Snapshot().Values.All(c => c.State != FeatureSupportState.VerifiedWrite),
            "Non-target model must never receive VerifiedWrite.");
        Check(!nonTargetRegistry.CanWrite(FeatureIds.ConservationMode),
            "CanWrite must return false on non-target models even if IsVerified is true.");
        Check(nonTargetRegistry.Get(FeatureIds.ConservationMode)?.State == FeatureSupportState.UnverifiedWrite,
            "Writable feature on non-target model must downgrade to UnverifiedWrite.");

        var nonTargetByIdentity = CapabilityRegistry.EvaluateModelScoped("LENOVO", "21V1", "SQCN27WW", sampleObservations);
        Check(nonTargetByIdentity.All(c => c.State != FeatureSupportState.VerifiedWrite),
            "Identity-based EvaluateModelScoped must reject VerifiedWrite on non-21V0 models.");
    }

    // ==================== EXPANDED CHECKS: BatteryPowerEstimator ====================
    {
        DateTimeOffset t0 = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

        // Insufficient samples (< 3) withheld, then 3+ discharging samples -> accurate ETA + Korean FormatEta()
        var dischargingEst = new BatteryPowerEstimator(() => t0);
        var d1 = dischargingEst.AddSample(false, false, true, false, 0, 10.0, 30000, 60000, t0);
        var d2 = dischargingEst.AddSample(false, false, true, false, 0, 12.0, 30000, 60000, t0.AddSeconds(5));
        Check(!d1.HasSufficientSamples && d1.EstimatedRemaining is null && d1.FormatEta() == "" && d1.Status == BatteryEtaStatus.InsufficientData,
            "Estimator must withhold ETA with 1 sample.");
        Check(!d2.HasSufficientSamples && d2.EstimatedRemaining is null && d2.FormatEta() == "" && d2.Status == BatteryEtaStatus.InsufficientData,
            "Estimator must withhold ETA with 2 samples (< MinSamples).");

        var d3 = dischargingEst.AddSample(false, false, true, false, 0, 14.0, 30000, 60000, t0.AddSeconds(10));
        // Avg = (10 + 12 + 14) / 3 = 12W; 30Wh / 12W = 2.5h = 2시간 30분
        Check(d3.HasSufficientSamples && d3.SampleCount == 3 && d3.Status == BatteryEtaStatus.Discharging,
            "Estimator must enter Discharging status once 3 valid samples are collected.");
        Check(d3.SmoothedDischargeWatts is double sw && Math.Abs(sw - 12.0) < 0.001,
            $"Smoothed discharge watts must equal moving average 12.0W (got {d3.SmoothedDischargeWatts}).");
        Check(d3.EstimatedRemaining == TimeSpan.FromHours(2.5),
            $"EstimatedRemaining must equal 2.5h (got {d3.EstimatedRemaining}).");
        LocalizationManager.Apply(AppLanguage.Korean);
        Check(d3.FormatEta() == "약 2시간 30분 남음",
            $"Discharging FormatEta() must format Korean duration cleanly (got '{d3.FormatEta()}').");
        LocalizationManager.Apply(AppLanguage.English);
        Check(d3.FormatEta() == "~2h 30m remaining",
            $"Discharging FormatEta() must format English duration cleanly (got '{d3.FormatEta()}').");
        LocalizationManager.Apply(AppLanguage.Korean);

        // Charging ETA -> accurate EstimatedTimeToFull + Korean/English FormatEta()
        var chargingEst = new BatteryPowerEstimator(() => t0);
        chargingEst.AddSample(true, true, false, false, 28.0, 0, 15000, 60000, t0);
        chargingEst.AddSample(true, true, false, false, 30.0, 0, 15000, 60000, t0.AddSeconds(5));
        var c3 = chargingEst.AddSample(true, true, false, false, 32.0, 0, 15000, 60000, t0.AddSeconds(10));
        // Avg = 30W; (60 - 15)Wh / 30W = 1.5h = 1시간 30분
        Check(c3.Status == BatteryEtaStatus.Charging && c3.HasSufficientSamples
            && c3.SmoothedChargeWatts is double cw && Math.Abs(cw - 30.0) < 0.001,
            "Charging estimator must average valid charge samples cleanly.");
        Check(c3.EstimatedTimeToFull == TimeSpan.FromHours(1.5),
            $"EstimatedTimeToFull must equal 1.5h (got {c3.EstimatedTimeToFull}).");
        Check(c3.FormatEta() == "완충까지 약 1시간 30분",
            $"Charging FormatEta() must format Korean charging ETA cleanly (got '{c3.FormatEta()}').");
        LocalizationManager.Apply(AppLanguage.English);
        Check(c3.FormatEta() == "~1h 30m until full",
            $"Charging FormatEta() must format English charging ETA cleanly (got '{c3.FormatEta()}').");
        LocalizationManager.Apply(AppLanguage.Korean);

        // Sub-hour charging ETA formatting check
        var subHourEst = new BatteryPowerEstimator(() => t0);
        subHourEst.AddSample(true, true, false, false, 30.0, 0, 45000, 60000, t0);
        subHourEst.AddSample(true, true, false, false, 30.0, 0, 45000, 60000, t0.AddSeconds(5));
        var subHour = subHourEst.AddSample(true, true, false, false, 30.0, 0, 45000, 60000, t0.AddSeconds(10));
        Check(subHour.FormatEta() == "완충까지 약 30분",
            $"Sub-hour charging FormatEta() must omit hours cleanly (got '{subHour.FormatEta()}').");
        LocalizationManager.Apply(AppLanguage.English);
        Check(subHour.FormatEta() == "~30m until full",
            $"Sub-hour English charging FormatEta() must omit hours cleanly (got '{subHour.FormatEta()}').");
        LocalizationManager.Apply(AppLanguage.System);

        // Conservation Mode active while charging -> ConservationActive, null ETA, empty FormatEta()
        var consEst = new BatteryPowerEstimator(() => t0);
        consEst.AddSample(true, true, false, true, 20.0, 0, 40000, 60000, t0);
        consEst.AddSample(true, true, false, true, 20.0, 0, 40000, 60000, t0.AddSeconds(5));
        var cons = consEst.AddSample(true, true, false, true, 20.0, 0, 40000, 60000, t0.AddSeconds(10));
        Check(cons.Status == BatteryEtaStatus.ConservationActive && cons.EstimatedTimeToFull is null && cons.EstimatedRemaining is null && cons.FormatEta() == "",
            "Conservation Mode while charging must report ConservationActive with null ETA and empty string.");

        // Near-zero power (< 0.5W), NaN/invalid capacity, and >48h ETA safely rejected/capped
        var lowPowerEst = new BatteryPowerEstimator(() => t0);
        for (int k = 0; k < 4; k++)
            lowPowerEst.AddSample(false, false, true, false, 0, 0.2, 30000, 60000, t0.AddSeconds(k * 5));
        var lowPower = lowPowerEst.AddSample(false, false, true, false, 0, 0.2, 30000, 60000, t0.AddSeconds(20));
        Check(lowPower.SampleCount == 0 && lowPower.EstimatedRemaining is null && lowPower.FormatEta() == "",
            "Near-zero power (< 0.5W) must be rejected from the sample buffer.");

        var nanResult = lowPowerEst.AddSample(false, false, true, false, 0, 10.0, double.NaN, 60000, t0.AddSeconds(25));
        var overCapResult = lowPowerEst.AddSample(false, false, true, false, 0, 10.0, 70000, 60000, t0.AddSeconds(30));
        Check(nanResult.Status == BatteryEtaStatus.InvalidData && nanResult.EstimatedRemaining is null && nanResult.FormatEta() == "",
            "NaN remaining capacity must yield InvalidData with null ETA.");
        Check(overCapResult.Status == BatteryEtaStatus.InvalidData && overCapResult.EstimatedRemaining is null,
            "Remaining capacity exceeding full capacity must yield InvalidData.");

        var cappedEst = new BatteryPowerEstimator(() => t0);
        cappedEst.AddSample(false, false, true, false, 0, 1.0, 60000, 60000, t0);
        cappedEst.AddSample(false, false, true, false, 0, 1.0, 60000, 60000, t0.AddSeconds(5));
        var capped = cappedEst.AddSample(false, false, true, false, 0, 1.0, 60000, 60000, t0.AddSeconds(10));
        Check(capped.HasSufficientSamples && capped.EstimatedRemaining is null && capped.FormatEta() == "",
            "ETAs exceeding 48 hours (60Wh / 1W = 60h) must be capped to null.");

        // Power state transition (Battery -> AC -> Battery) clears prior sample buffer cleanly
        var transitionEst = new BatteryPowerEstimator(() => t0);
        transitionEst.AddSample(false, false, true, false, 0, 10.0, 30000, 60000, t0);
        transitionEst.AddSample(false, false, true, false, 0, 10.0, 30000, 60000, t0.AddSeconds(5));
        var beforeSwitch = transitionEst.AddSample(false, false, true, false, 0, 10.0, 30000, 60000, t0.AddSeconds(10));
        Check(beforeSwitch.SampleCount == 3 && beforeSwitch.EstimatedRemaining is not null,
            "Pre-transition discharging state must have 3 buffered samples.");

        var afterSwitchToAc = transitionEst.AddSample(true, true, false, false, 25.0, 0, 30000, 60000, t0.AddSeconds(15));
        Check(afterSwitchToAc.SampleCount == 1 && afterSwitchToAc.SmoothedDischargeWatts is null
            && afterSwitchToAc.EstimatedRemaining is null && afterSwitchToAc.EstimatedTimeToFull is null,
            "Switching from Battery to AC must clear prior discharge buffer and restart sample count.");

        var afterSwitchBackToBattery = transitionEst.AddSample(false, false, true, false, 0, 11.0, 30000, 60000, t0.AddSeconds(20));
        Check(afterSwitchBackToBattery.SampleCount == 1 && afterSwitchBackToBattery.SmoothedChargeWatts is null
            && afterSwitchBackToBattery.EstimatedRemaining is null,
            "Switching from AC back to Battery must clear prior charge buffer cleanly.");
    }

    // ==================== EXPANDED CHECKS: WidgetSettingsStore ====================
    {
        string settingsPath = Path.Combine(root, "settings", "widgets.json");
        var store = new WidgetSettingsStore(settingsPath);

        var custom = new WidgetSettingsData
        {
            SchemaVersion = 1,
            DesktopOverlayEnabled = true,
            TaskbarMonitorEnabled = true,
            TrayIconShowsBatteryPercent = false,
            OverlayLayout = OverlayLayout.Vertical,
            OverlayMetrics = [WidgetMetricKind.BatteryPercent, WidgetMetricKind.CpuUsage, WidgetMetricKind.ThermalMode],
            TaskbarMetrics = [WidgetMetricKind.BatteryPercent, WidgetMetricKind.RamUsage],
            OverlayScale = 1.2,
            OverlayOpacity = 0.0,
            OverlayCornerRadius = 6,
            ThemeMode = WidgetThemeMode.Dark,
            PreferredMonitorDevice = @"\\.\DISPLAY1",
            OverlayLeft = 140.5,
            OverlayTop = 220.25,
            OverlayTopmost = false,
            OverlayClickThrough = true,
            OverlayLockPosition = true,
            OverlayAutoHideFullscreen = false,
            OverlaySnapToEdges = false,
            OverlayCornerSnap = OverlayCornerSnap.TopRight,
            QuickPanelPinned = true,
            RefreshPolicy = WidgetRefreshPolicy.Responsive
        };

        // Save first so Load() reads strictly from temp file without touching host %LOCALAPPDATA% or HKCU
        store.Save(custom);
        Check(File.Exists(settingsPath), "WidgetSettingsStore.Save must persist JSON in the configured path.");
        WidgetSettingsData loaded = store.Load();
        Check(loaded.SchemaVersion == 1
            && loaded.DesktopOverlayEnabled
            && loaded.TaskbarMonitorEnabled
            && !loaded.TrayIconShowsBatteryPercent
            && loaded.OverlayLayout == OverlayLayout.Vertical
            && loaded.OverlayMetrics.SequenceEqual(custom.OverlayMetrics)
            && loaded.TaskbarMetrics.SequenceEqual(custom.TaskbarMetrics)
            && Math.Abs(loaded.OverlayScale - 1.2) < 0.001
            && Math.Abs(loaded.OverlayOpacity - 0.0) < 0.001
            && Math.Abs(loaded.OverlayCornerRadius - 6.0) < 0.001
            && loaded.ThemeMode == WidgetThemeMode.Dark
            && loaded.PreferredMonitorDevice == @"\\.\DISPLAY1"
            && loaded.OverlayLeft == 140.5
            && loaded.OverlayTop == 220.25
            && !loaded.OverlayTopmost
            && loaded.OverlayClickThrough
            && loaded.OverlayLockPosition
            && !loaded.OverlayAutoHideFullscreen
            && !loaded.OverlaySnapToEdges
            && loaded.OverlayCornerSnap == OverlayCornerSnap.TopRight
            && loaded.QuickPanelPinned
            && loaded.RefreshPolicy == WidgetRefreshPolicy.Responsive,
            "WidgetSettingsStore must losslessly round-trip schema v1 JSON settings.");

        // Normalize() clamping, NaN coordinate clearing, metric deduplication & invalid enum filtering
        var dirtyLow = new WidgetSettingsData
        {
            SchemaVersion = 99,
            OverlayScale = 0.1,
            OverlayOpacity = -0.25,
            OverlayCornerRadius = -5,
            OverlayCornerSnap = (OverlayCornerSnap)999,
            OverlayLeft = double.NaN,
            OverlayTop = double.PositiveInfinity,
            PreferredMonitorDevice = null!,
            OverlayMetrics = [WidgetMetricKind.BatteryPercent, WidgetMetricKind.BatteryPercent, (WidgetMetricKind)999, WidgetMetricKind.CpuUsage],
            TaskbarMetrics = [(WidgetMetricKind)(-1), WidgetMetricKind.RamUsage, WidgetMetricKind.RamUsage]
        }.Normalize();
        Check(dirtyLow.SchemaVersion == 1, "Normalize must enforce SchemaVersion == 1.");
        Check(Math.Abs(dirtyLow.OverlayScale - 0.85) < 0.0001, "Normalize must clamp low OverlayScale to 0.85.");
        Check(Math.Abs(dirtyLow.OverlayOpacity - 0.0) < 0.0001, "Normalize must clamp negative OverlayOpacity to 0.0 (100% transparent).");
        Check(Math.Abs(dirtyLow.OverlayCornerRadius - 0.0) < 0.0001, "Normalize must clamp negative OverlayCornerRadius to 0.");
        Check(dirtyLow.OverlayCornerSnap == OverlayCornerSnap.None, "Normalize must coerce undefined OverlayCornerSnap to None.");
        Check(dirtyLow.OverlayLeft is null && dirtyLow.OverlayTop is null, "Normalize must clear NaN and Infinity coordinates.");
        Check(dirtyLow.PreferredMonitorDevice == "", "Normalize must coerce null PreferredMonitorDevice to empty string.");
        Check(dirtyLow.OverlayMetrics.SequenceEqual([WidgetMetricKind.BatteryPercent, WidgetMetricKind.CpuUsage]),
            "Normalize must deduplicate OverlayMetrics and strip undefined enum values.");
        Check(dirtyLow.TaskbarMetrics.SequenceEqual([WidgetMetricKind.RamUsage]),
            "Normalize must deduplicate TaskbarMetrics and strip undefined enum values.");

        var dirtyHigh = new WidgetSettingsData
        {
            OverlayScale = 5.0,
            OverlayOpacity = 2.5,
            OverlayCornerRadius = 99.0
        }.Normalize();
        Check(Math.Abs(dirtyHigh.OverlayScale - 1.35) < 0.0001
            && Math.Abs(dirtyHigh.OverlayOpacity - 1.0) < 0.0001
            && Math.Abs(dirtyHigh.OverlayCornerRadius - 24.0) < 0.0001,
            "Normalize must clamp high OverlayScale to 1.35, OverlayOpacity to 1.0, and OverlayCornerRadius to 24.");

        var dirtyNan = new WidgetSettingsData
        {
            OverlayScale = double.NaN,
            OverlayOpacity = double.NegativeInfinity,
            OverlayCornerRadius = double.NaN
        }.Normalize();
        Check(Math.Abs(dirtyNan.OverlayScale - 1.0) < 0.0001
            && Math.Abs(dirtyNan.OverlayOpacity - 0.92) < 0.0001
            && Math.Abs(dirtyNan.OverlayCornerRadius - 16.0) < 0.0001,
            "Normalize must reset non-finite scale/opacity/corner-radius to defaults.");

        // ResetToDefaults() restores defaults and fires Changed event
        WidgetSettingsData? changedPayload = null;
        int changedCount = 0;
        store.Changed += (_, data) => { changedCount++; changedPayload = data; };
        WidgetSettingsData reset = store.ResetToDefaults();
        WidgetSettingsData defaults = WidgetSettingsData.Defaults.Normalize();
        Check(changedCount == 1 && changedPayload is not null, "ResetToDefaults must fire Changed event once.");
        Check(!reset.DesktopOverlayEnabled && !reset.TaskbarMonitorEnabled && reset.TrayIconShowsBatteryPercent
            && reset.OverlayLayout == defaults.OverlayLayout
            && reset.OverlayMetrics.SequenceEqual(defaults.OverlayMetrics)
            && reset.TaskbarMetrics.SequenceEqual(defaults.TaskbarMetrics)
            && reset.OverlayLeft is null && reset.OverlayTop is null
            && reset.RefreshPolicy == WidgetRefreshPolicy.Balanced,
            "ResetToDefaults must restore default settings.");

        // GetRefreshInterval across PowerSaver/Balanced/Responsive, AC vs Battery, active UI vs hidden
        Check(WidgetSettingsStore.GetRefreshInterval(WidgetRefreshPolicy.PowerSaver, onBattery: false, hasActiveUi: false) == TimeSpan.FromSeconds(60),
            "Hidden UI must always use 60s background refresh interval (PowerSaver/AC).");
        Check(WidgetSettingsStore.GetRefreshInterval(WidgetRefreshPolicy.Responsive, onBattery: true, hasActiveUi: false) == TimeSpan.FromSeconds(60),
            "Hidden UI must always use 60s background refresh interval (Responsive/Battery).");
        Check(WidgetSettingsStore.GetRefreshInterval(WidgetRefreshPolicy.PowerSaver, onBattery: false, hasActiveUi: true) == TimeSpan.FromSeconds(5),
            "PowerSaver on AC with active UI must refresh every 5s.");
        Check(WidgetSettingsStore.GetRefreshInterval(WidgetRefreshPolicy.PowerSaver, onBattery: true, hasActiveUi: true) == TimeSpan.FromSeconds(8),
            "PowerSaver on Battery with active UI must refresh every 8s.");
        Check(WidgetSettingsStore.GetRefreshInterval(WidgetRefreshPolicy.Balanced, onBattery: false, hasActiveUi: true) == TimeSpan.FromSeconds(3),
            "Balanced on AC with active UI must refresh every 3s.");
        Check(WidgetSettingsStore.GetRefreshInterval(WidgetRefreshPolicy.Balanced, onBattery: true, hasActiveUi: true) == TimeSpan.FromSeconds(5),
            "Balanced on Battery with active UI must refresh every 5s.");
        Check(WidgetSettingsStore.GetRefreshInterval(WidgetRefreshPolicy.Responsive, onBattery: false, hasActiveUi: true) == TimeSpan.FromSeconds(2),
            "Responsive on AC with active UI must refresh every 2s.");
        Check(WidgetSettingsStore.GetRefreshInterval(WidgetRefreshPolicy.Responsive, onBattery: true, hasActiveUi: true) == TimeSpan.FromSeconds(4),
            "Responsive on Battery with active UI must refresh every 4s.");
    }

    // ==================== EXPANDED CHECKS: MonitorHelper ====================
    {
        WpfRect workArea = new(0, 0, 1920, 1032);
        const double widgetW = 200;
        const double widgetH = 36;

        // SnapToEdges: left, right, top, bottom, middle (unsnapped), outside (clamped)
        var snapLeft = MonitorHelper.SnapToEdges(8, 200, widgetW, widgetH, workArea, thresholdDip: 14);
        Check(snapLeft.Left == 0 && snapLeft.Top == 200, "SnapToEdges must snap within threshold of left edge.");

        var snapRight = MonitorHelper.SnapToEdges(1712, 200, widgetW, widgetH, workArea, thresholdDip: 14);
        Check(snapRight.Left == 1720 && snapRight.Top == 200, "SnapToEdges must snap within threshold of right edge.");

        var snapTop = MonitorHelper.SnapToEdges(400, 10, widgetW, widgetH, workArea, thresholdDip: 14);
        Check(snapTop.Left == 400 && snapTop.Top == 0, "SnapToEdges must snap within threshold of top edge.");

        var snapBottom = MonitorHelper.SnapToEdges(400, 990, widgetW, widgetH, workArea, thresholdDip: 14);
        Check(snapBottom.Left == 400 && snapBottom.Top == 996, "SnapToEdges must snap within threshold of bottom edge.");

        var unsnappedMid = MonitorHelper.SnapToEdges(500, 400, widgetW, widgetH, workArea, thresholdDip: 14);
        Check(unsnappedMid.Left == 500 && unsnappedMid.Top == 400, "SnapToEdges must leave middle positions unsnapped.");

        var clampedOutside = MonitorHelper.SnapToEdges(-50, 1200, widgetW, widgetH, workArea, thresholdDip: 14);
        Check(clampedOutside.Left == 0 && clampedOutside.Top == 996, "SnapToEdges must clamp out-of-bounds coordinates inside work area.");

        // ComputeCornerPosition & DetectCornerNear for all 4 screen corners
        var tl = MonitorHelper.ComputeCornerPosition(OverlayCornerSnap.TopLeft, widgetW, widgetH, workArea, marginDip: 8);
        Check(tl.Left == 8 && tl.Top == 8, "ComputeCornerPosition TopLeft must anchor with 8 DIP margin.");

        var tr = MonitorHelper.ComputeCornerPosition(OverlayCornerSnap.TopRight, widgetW, widgetH, workArea, marginDip: 8);
        Check(tr.Left == 1712 && tr.Top == 8, "ComputeCornerPosition TopRight must anchor with 8 DIP margin.");

        var bl = MonitorHelper.ComputeCornerPosition(OverlayCornerSnap.BottomLeft, widgetW, widgetH, workArea, marginDip: 8);
        Check(bl.Left == 8 && bl.Top == 988, "ComputeCornerPosition BottomLeft must anchor with 8 DIP margin.");

        var br = MonitorHelper.ComputeCornerPosition(OverlayCornerSnap.BottomRight, widgetW, widgetH, workArea, marginDip: 8);
        Check(br.Left == 1712 && br.Top == 988, "ComputeCornerPosition BottomRight must anchor with 8 DIP margin.");

        Check(MonitorHelper.DetectCornerNear(10, 12, widgetW, widgetH, workArea, thresholdDip: 24) == OverlayCornerSnap.TopLeft,
            "DetectCornerNear must detect TopLeft corner.");
        Check(MonitorHelper.DetectCornerNear(1710, 10, widgetW, widgetH, workArea, thresholdDip: 24) == OverlayCornerSnap.TopRight,
            "DetectCornerNear must detect TopRight corner.");
        Check(MonitorHelper.DetectCornerNear(12, 985, widgetW, widgetH, workArea, thresholdDip: 24) == OverlayCornerSnap.BottomLeft,
            "DetectCornerNear must detect BottomLeft corner.");
        Check(MonitorHelper.DetectCornerNear(1710, 990, widgetW, widgetH, workArea, thresholdDip: 24) == OverlayCornerSnap.BottomRight,
            "DetectCornerNear must detect BottomRight corner.");
        Check(MonitorHelper.DetectCornerNear(10, 400, widgetW, widgetH, workArea, thresholdDip: 24) == OverlayCornerSnap.None,
            "DetectCornerNear must return None when near only a single edge.");
        Check(MonitorHelper.DetectCornerNear(500, 400, widgetW, widgetH, workArea, thresholdDip: 24) == OverlayCornerSnap.None,
            "DetectCornerNear must return None in the middle of the screen.");

        // 0% background opacity (100% transparent) must drop border alpha to 0 and keep surface alpha at 1 for hit-testing
        Exception? themeProbeError = null;
        var themeChecks = new List<(bool Ok, string Message)>();
        var themeThread = new Thread(() =>
        {
            try
            {
                foreach (WidgetThemeMode mode in new[] { WidgetThemeMode.Dark, WidgetThemeMode.Light })
                {
                    var probeBorder = new System.Windows.Controls.Border();
                    WindowChrome.ApplyWidgetThemeResources(probeBorder, mode, opacity: 0.0, transparentTaskbar: false);
                    var surface = probeBorder.Resources["OverlaySurfaceBrush"] as System.Windows.Media.SolidColorBrush;
                    var border = probeBorder.Resources["OverlayBorderBrush"] as System.Windows.Media.SolidColorBrush;
                    themeChecks.Add((surface is not null && surface.Color.A == 1,
                        $"ApplyWidgetThemeResources({mode}, 0.0) must use alpha=1 transparent surface for hit-testing."));
                    themeChecks.Add((border is not null && border.Color.A == 0,
                        $"ApplyWidgetThemeResources({mode}, 0.0) must use fully transparent border."));
                }
            }
            catch (Exception ex)
            {
                themeProbeError = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        themeThread.SetApartmentState(ApartmentState.STA);
        themeThread.Start();
        themeThread.Join();
        if (themeProbeError is not null)
            throw new InvalidOperationException($"Theme probe failed: {themeProbeError.Message}", themeProbeError);
        foreach (var (ok, message) in themeChecks)
            Check(ok, message);

        // LocalizationManager + all Resources/Strings.*.xaml parity and Language setting round-trip
        Check(LocalizationManager.ResolveCultureCode(AppLanguage.Korean, new CultureInfo("en-US")) == "ko",
            "Explicit Korean language must resolve to 'ko'.");
        Check(LocalizationManager.ResolveCultureCode(AppLanguage.English, new CultureInfo("ko-KR")) == "en",
            "Explicit English language must resolve to 'en'.");
        Check(LocalizationManager.ResolveCultureCode(AppLanguage.Japanese, new CultureInfo("en-US")) == "ja",
            "Explicit Japanese language must resolve to 'ja'.");
        Check(LocalizationManager.ResolveCultureCode(AppLanguage.ChineseSimplified, new CultureInfo("en-US")) == "zh-Hans",
            "Explicit Simplified Chinese must resolve to 'zh-Hans'.");
        Check(LocalizationManager.ResolveCultureCode(AppLanguage.ChineseTraditional, new CultureInfo("en-US")) == "zh-Hant",
            "Explicit Traditional Chinese must resolve to 'zh-Hant'.");
        Check(LocalizationManager.ResolveCultureCode(AppLanguage.German, new CultureInfo("en-US")) == "de",
            "Explicit German language must resolve to 'de'.");
        Check(LocalizationManager.ResolveCultureCode(AppLanguage.Spanish, new CultureInfo("en-US")) == "es",
            "Explicit Spanish language must resolve to 'es'.");
        Check(LocalizationManager.ResolveCultureCode(AppLanguage.System, new CultureInfo("ko-KR")) == "ko",
            "System language on ko-KR must resolve to 'ko'.");
        Check(LocalizationManager.ResolveCultureCode(AppLanguage.System, new CultureInfo("ja-JP")) == "ja",
            "System language on ja-JP must resolve to 'ja'.");
        Check(LocalizationManager.ResolveCultureCode(AppLanguage.System, new CultureInfo("zh-CN")) == "zh-Hans",
            "System language on zh-CN must resolve to 'zh-Hans'.");
        Check(LocalizationManager.ResolveCultureCode(AppLanguage.System, new CultureInfo("zh-TW")) == "zh-Hant",
            "System language on zh-TW must resolve to 'zh-Hant'.");
        Check(LocalizationManager.ResolveCultureCode(AppLanguage.System, new CultureInfo("de-DE")) == "de",
            "System language on de-DE must resolve to 'de'.");
        Check(LocalizationManager.ResolveCultureCode(AppLanguage.System, new CultureInfo("es-ES")) == "es",
            "System language on es-ES must resolve to 'es'.");
        Check(LocalizationManager.ResolveCultureCode(AppLanguage.System, new CultureInfo("fr-FR")) == "en",
            "System language on unsupported locale must fall back to 'en'.");

        var i18nSourceDir = new DirectoryInfo(AppContext.BaseDirectory);
        while (i18nSourceDir is not null && !File.Exists(Path.Combine(i18nSourceDir.FullName, "OpenVantage.csproj")))
            i18nSourceDir = i18nSourceDir.Parent;
        Check(i18nSourceDir is not null, "Localization parity checks must run inside the source tree.");
        string i18nRepoRoot = i18nSourceDir!.FullName;

        string resourcesDir = Path.Combine(i18nRepoRoot, "Resources");
        string enStringsPath = Path.Combine(resourcesDir, "Strings.en.xaml");
        Check(File.Exists(enStringsPath), "Resources/Strings.en.xaml must exist.");
        XNamespace xNsLocal = "http://schemas.microsoft.com/winfx/2006/xaml";
        var enKeys = XDocument.Load(enStringsPath).Root!.Elements()
            .ToDictionary(e => e.Attribute(xNsLocal + "Key")!.Value, e => e.Value, StringComparer.Ordinal);
        Check(enKeys.Count >= 100, $"Strings.en.xaml must define full UI string table (got {enKeys.Count}).");
        Check(enKeys.Values.All(v => !string.IsNullOrWhiteSpace(v)), "Strings.en.xaml must not contain empty values.");

        string[] allStringFiles = Directory.GetFiles(resourcesDir, "Strings.*.xaml");
        Check(allStringFiles.Length >= 7, $"Expected at least 7 language dictionaries (found {allStringFiles.Length}).");
        foreach (string langFile in allStringFiles)
        {
            string fileName = Path.GetFileName(langFile);
            var langKeys = XDocument.Load(langFile).Root!.Elements()
                .ToDictionary(e => e.Attribute(xNsLocal + "Key")!.Value, e => e.Value, StringComparer.Ordinal);
            string[] missing = enKeys.Keys.Except(langKeys.Keys, StringComparer.Ordinal).ToArray();
            string[] extra = langKeys.Keys.Except(enKeys.Keys, StringComparer.Ordinal).ToArray();
            Check(missing.Length == 0, $"{fileName} is missing keys: {string.Join(", ", missing)}");
            Check(extra.Length == 0, $"{fileName} has extra keys not in en: {string.Join(", ", extra)}");
            Check(langKeys.Values.All(v => !string.IsNullOrWhiteSpace(v)), $"{fileName} must not contain empty values.");
        }

        // Taskbar Monitor Z-order safety & hit-testable background regression guard
        Check(MonitorHelper.IsWindowAbove(IntPtr.Zero, IntPtr.Zero), "IsWindowAbove must handle zero handles safely.");
        string taskbarXaml = File.ReadAllText(Path.Combine(i18nRepoRoot, "TaskbarMonitorWindow.xaml"));
        Check(taskbarXaml.Contains("#01000000", StringComparison.OrdinalIgnoreCase),
            "TaskbarMonitorWindow.xaml must use hit-testable transparent background (#01000000) to prevent clicks falling through to Shell_TrayWnd.");

        var badLang = new WidgetSettingsData { Language = (AppLanguage)999 }.Normalize();
        Check(badLang.Language == AppLanguage.System, "Normalize must coerce invalid AppLanguage enum to System.");

        // RecoverBounds: off-screen saved coords recover cleanly onto primary / preferred monitor
        MonitorDescriptor primary = new(@"\\.\DISPLAY1", "Display 1", new WpfRect(0, 0, 1920, 1032), new WpfRect(0, 0, 1920, 1080), new WpfRect(0, 0, 1920, 1032), 96, true);
        MonitorDescriptor secondary = new(@"\\.\DISPLAY2", "Display 2", new WpfRect(1920, 0, 1920, 1032), new WpfRect(1920, 0, 1920, 1080), new WpfRect(1920, 0, 1920, 1032), 96, false);
        MonitorDescriptor[] twoMonitors = [primary, secondary];

        var recPrimary = MonitorHelper.RecoverBounds(5000, 3000, widgetW, widgetH, twoMonitors, "");
        Check(recPrimary.MonitorDevice == @"\\.\DISPLAY1"
            && recPrimary.Left >= primary.WorkAreaDip.Left && recPrimary.Left + widgetW <= primary.WorkAreaDip.Right
            && recPrimary.Top >= primary.WorkAreaDip.Top && recPrimary.Top + widgetH <= primary.WorkAreaDip.Bottom,
            "RecoverBounds must recover off-screen coordinates onto primary monitor work area.");

        var recPreferred = MonitorHelper.RecoverBounds(5000, 3000, widgetW, widgetH, twoMonitors, @"\\.\DISPLAY2");
        Check(recPreferred.MonitorDevice == @"\\.\DISPLAY2"
            && recPreferred.Left >= secondary.WorkAreaDip.Left && recPreferred.Left + widgetW <= secondary.WorkAreaDip.Right
            && recPreferred.Top >= secondary.WorkAreaDip.Top && recPreferred.Top + widgetH <= secondary.WorkAreaDip.Bottom,
            "RecoverBounds must recover off-screen coordinates onto preferred monitor when present.");

        var recUnplugged = MonitorHelper.RecoverBounds(2500, 200, widgetW, widgetH, [primary], @"\\.\DISPLAY2");
        Check(recUnplugged.MonitorDevice == @"\\.\DISPLAY1"
            && recUnplugged.Left >= primary.WorkAreaDip.Left && recUnplugged.Left + widgetW <= primary.WorkAreaDip.Right
            && recUnplugged.Top >= primary.WorkAreaDip.Top && recUnplugged.Top + widgetH <= primary.WorkAreaDip.Bottom,
            "RecoverBounds must fall back to primary monitor when previously used secondary monitor is unplugged.");

        // ComputeAnchorPopupPosition: bottom-right tray, top-left edge, near right edge -> 100% inside work area
        const double popupW = 348;
        const double popupH = 420;
        foreach (var (anchor, label) in new[]
        {
            (new WpfRect(1800, 1032, 120, 48), "bottom-right tray"),
            (new WpfRect(0, 0, 180, 32), "top-left edge"),
            (new WpfRect(1880, 500, 40, 32), "near right edge")
        })
        {
            var (pl, pt) = MonitorHelper.ComputeAnchorPopupPosition(anchor, popupW, popupH, workArea);
            Check(pl >= workArea.Left && pl + popupW <= workArea.Right && pt >= workArea.Top && pt + popupH <= workArea.Bottom,
                $"ComputeAnchorPopupPosition must keep popup 100% inside work area for {label} (got {pl},{pt}).");
        }
        var trayPopup = MonitorHelper.ComputeAnchorPopupPosition(new WpfRect(1800, 1032, 120, 48), popupW, popupH, workArea);
        Check(trayPopup.Top + popupH <= 1032, "Popup anchored to bottom-right tray must open above the taskbar.");
        var topLeftPopup = MonitorHelper.ComputeAnchorPopupPosition(new WpfRect(0, 0, 180, 32), popupW, popupH, workArea);
        Check(topLeftPopup.Top >= 32, "Popup anchored to top-left edge must open below the anchor.");

        // ComputeTaskbarGapPx: live 21V0 geometry [1504, 2372] at 2880x1800 (200% DPI)
        WpfRect monitor21V0 = new(0, 0, 2880, 1800);
        WpfRect taskbar21V0 = new(0, 1704, 2880, 96);
        WpfRect tray21V0 = new(2372, 1704, 508, 96);
        WpfRect[] occupied21V0 =
        [
            new(0, 0, 65535, 67239),        // Oversized CoreWindow bridge that must be ignored
            new(900, 1704, 604, 96)         // Taskbar buttons ending at x = 1504
        ];
        WpfRect? gap21V0 = MonitorHelper.ComputeTaskbarGapPx(taskbar21V0, monitor21V0, tray21V0, occupied21V0, 400, 60, 16);
        Check(gap21V0 is WpfRect g
            && g.Left == 1956 && g.Top == 1722 && g.Width == 400 && g.Height == 60
            && g.Left >= 1504 + 16 && g.Right <= 2372 - 16,
            $"ComputeTaskbarGapPx must place overlay right-aligned inside the live 21V0 gap [1504, 2372] (got {gap21V0}).");

        // Crowded taskbar, missing tray, empty buttons, insufficient gap -> null (safe fallback)
        Check(MonitorHelper.ComputeTaskbarGapPx(taskbar21V0, monitor21V0, tray21V0, [new WpfRect(900, 1704, 1300, 96)], 400, 60, 16) is null,
            "Crowded taskbar with insufficient gap must return null.");
        Check(MonitorHelper.ComputeTaskbarGapPx(taskbar21V0, monitor21V0, WpfRect.Empty, occupied21V0, 400, 60, 16) is null,
            "Missing TrayNotifyWnd rect must return null.");
        Check(MonitorHelper.ComputeTaskbarGapPx(taskbar21V0, monitor21V0, tray21V0, [], 400, 60, 16) is null,
            "Empty occupied buttons list must return null.");
        Check(MonitorHelper.ComputeTaskbarGapPx(taskbar21V0, monitor21V0, tray21V0, occupied21V0, 400, 120, 16) is null,
            "Overlay taller than taskbar must return null.");
    }

    // ==================== EXPANDED CHECKS: CommandLine (status --json) ====================
    {
        string offlineJson = CommandLine.BuildStatusJson(live: false);
        using JsonDocument doc = JsonDocument.Parse(offlineJson);
        JsonElement rootEl = doc.RootElement;
        Check(rootEl.GetProperty("schemaVersion").GetInt32() == 1, "status --json must report schemaVersion == 1.");
        Check(rootEl.GetProperty("ok").GetBoolean(), "Offline empty status snapshot must report ok == true.");

        foreach (string expectedKey in new[] { "schemaVersion", "ok", "generatedAtUtc", "device", "battery", "power", "display", "hardware", "system", "eventMonitor", "capabilities", "errors" })
            Check(rootEl.TryGetProperty(expectedKey, out _), $"status --json must contain camelCase property '{expectedKey}'.");

        JsonElement capsEl = rootEl.GetProperty("capabilities");
        string[] expectedFeatureIds =
        [
            FeatureIds.ConservationMode, FeatureIds.RapidCharge, FeatureIds.NightCharge,
            FeatureIds.AlwaysOnUsb, FeatureIds.WindowsPowerMode, FeatureIds.LenovoThermalMode,
            FeatureIds.RefreshRate, FeatureIds.Brightness, FeatureIds.KeyboardBacklight,
            FeatureIds.KeyboardBacklightAutoDim, FeatureIds.KeyboardBacklightReserve,
            FeatureIds.FnLock, FeatureIds.Touchpad, FeatureIds.Camera,
            FeatureIds.AdapterPower, FeatureIds.BatteryDetails
        ];
        Check(capsEl.ValueKind == JsonValueKind.Array && capsEl.GetArrayLength() == expectedFeatureIds.Length,
            $"status --json capabilities must contain all {expectedFeatureIds.Length} FeatureIds (got {capsEl.GetArrayLength()}).");
        var actualCapIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement cap in capsEl.EnumerateArray())
        {
            string? id = cap.GetProperty("id").GetString();
            JsonElement stateProp = cap.GetProperty("state");
            Check(!string.IsNullOrWhiteSpace(id), "Every capability entry must have a non-empty camelCase id.");
            Check(stateProp.ValueKind == JsonValueKind.String && Enum.TryParse<FeatureSupportState>(stateProp.GetString(), out _),
                $"Capability '{id}' state must serialize as a FeatureSupportState enum string (got {stateProp}).");
            actualCapIds.Add(id!);
        }
        Check(expectedFeatureIds.All(actualCapIds.Contains), "status --json capabilities must cover every FeatureIds constant.");

        StatusSnapshot fatal = CommandLine.BuildFatalErrorSnapshot("test error");
        string fatalJson = CommandLine.SerializeStatusSnapshot(fatal);
        using JsonDocument fatalDoc = JsonDocument.Parse(fatalJson);
        JsonElement fatalRoot = fatalDoc.RootElement;
        Check(!fatalRoot.GetProperty("ok").GetBoolean(), "BuildFatalErrorSnapshot must serialize ok == false.");
        JsonElement fatalErrors = fatalRoot.GetProperty("errors");
        Check(fatalErrors.GetArrayLength() == 1
            && fatalErrors[0].GetProperty("subsystem").GetString() == "fatal"
            && fatalErrors[0].GetProperty("message").GetString() == "test error",
            "BuildFatalErrorSnapshot must emit a single fatal subsystem error with the supplied message.");
    }

    // ==================== EXPANDED CHECKS: MainWindow.FilterAndSortUpdates ====================
    {
        LenovoUpdateItem[] fixtures =
        [
            new() { Title = "Realtek Audio Package", Category = "Audio", Version = "6.0.9500", ReleaseDate = "2026-02-10", Comparison = "버전 비교 불가", Detail = "Audio driver package" },
            new() { Title = "AMD Graphics Driver", Category = "Display", Version = "31.0.22011", ReleaseDate = "2026-03-15", Comparison = "최신", Detail = "Installed 31.0.22011" },
            new() { Title = "BIOS Update Utility", Category = "BIOS", Version = "SQCN28WW", ReleaseDate = "2026-04-01", Comparison = "업데이트 필요", Detail = "Installed SQCN27WW -> SQCN28WW", IsBios = true },
            new() { Title = "WLAN Package", Category = "Networking", Version = "23.40.0", ReleaseDate = "2026-05-01", Comparison = "버전 비교 불가", Detail = "메타데이터 확인 실패: timeout" }
        ];

        var onlyNeeded = MainWindow.FilterAndSortUpdates(fixtures, onlyUpdatesNeeded: true, "All", "Default", "");
        Check(onlyNeeded.Count == 1 && onlyNeeded[0].Title == "BIOS Update Utility",
            "onlyUpdatesNeeded must filter to items requiring update.");

        var statusAvail = MainWindow.FilterAndSortUpdates(fixtures, false, "Available", "Default", "");
        Check(statusAvail.Count == 1 && statusAvail[0].Title == "BIOS Update Utility", "statusFilter='Available' must return available updates.");

        var statusUpToDate = MainWindow.FilterAndSortUpdates(fixtures, false, "UpToDate", "Default", "");
        Check(statusUpToDate.Count == 1 && statusUpToDate[0].Title == "AMD Graphics Driver", "statusFilter='UpToDate' must return up-to-date items.");

        var statusNotComp = MainWindow.FilterAndSortUpdates(fixtures, false, "NotComparable", "Default", "");
        Check(statusNotComp.Count == 1 && statusNotComp[0].Title == "Realtek Audio Package", "statusFilter='NotComparable' must exclude errors and return non-comparable items.");

        var statusErr = MainWindow.FilterAndSortUpdates(fixtures, false, "Error", "Default", "");
        Check(statusErr.Count == 1 && statusErr[0].Title == "WLAN Package", "statusFilter='Error' must return failed metadata/download items.");

        var sortName = MainWindow.FilterAndSortUpdates(fixtures, false, "All", "Name", "");
        Check(sortName.Select(x => x.Title).SequenceEqual(["AMD Graphics Driver", "BIOS Update Utility", "Realtek Audio Package", "WLAN Package"]),
            "sortMode='Name' must sort alphabetically by Title.");

        var sortStatus = MainWindow.FilterAndSortUpdates(fixtures, false, "All", "Status", "");
        Check(sortStatus.Select(x => x.Title).SequenceEqual(["BIOS Update Utility", "WLAN Package", "Realtek Audio Package", "AMD Graphics Driver"]),
            "sortMode='Status' must rank Available -> Error -> NotComparable -> UpToDate.");

        var sortDate = MainWindow.FilterAndSortUpdates(fixtures, false, "All", "ReleaseDate", "");
        Check(sortDate.Select(x => x.ReleaseDate).SequenceEqual(["2026-05-01", "2026-04-01", "2026-03-15", "2026-02-10"]),
            "sortMode='ReleaseDate' must sort newest release date first.");

        Check(MainWindow.FilterAndSortUpdates(fixtures, false, "All", "Default", "realtek").Count == 1,
            "searchQuery must match Title case-insensitively.");
        Check(MainWindow.FilterAndSortUpdates(fixtures, false, "All", "Default", "BIOS").Count == 1,
            "searchQuery must match Category.");
        Check(MainWindow.FilterAndSortUpdates(fixtures, false, "All", "Default", "31.0.22011").Count == 1,
            "searchQuery must match Version.");
        Check(MainWindow.FilterAndSortUpdates(fixtures, false, "All", "Default", "nonexistent-driver").Count == 0,
            "searchQuery with no match must return empty list.");
    }

    Console.WriteLine($"PASS: {passed} hardware-free verification checks.");

    // ==================== OFF-SCREEN WPF VISUAL RENDER VERIFICATION ====================
    if (!string.IsNullOrWhiteSpace(renderPreviewsDir))
    {
        int renderPassed = RunOffscreenVisualRenderVerification(sourceDirectory!.FullName, renderPreviewsDir);
        Console.WriteLine($"PASS: {renderPassed} off-screen visual render checks (total {passed + renderPassed}).");
    }
}
finally
{
    try { Directory.Delete(root, recursive: true); } catch { }
}

static int RunOffscreenVisualRenderVerification(string sourceDir, string outputDir)
{
    Directory.CreateDirectory(outputDir);
    int renderChecks = 0;
    Exception? staError = null;
    var renderedManifest = new List<(string FileName, int Width, int Height, long Bytes, int DistinctColors)>();

    var staThread = new Thread(() =>
    {
        string hostWidgetsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenVantage",
            "widgets.json");
        bool hadHostWidgetsJson = File.Exists(hostWidgetsPath);

        WpfApplication? app = null;
        AppState? appState = null;
        try
        {
            app = WpfApplication.Current ?? new WpfApplication { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            LoadAppXamlResources(app, Path.Combine(sourceDir, "App.xaml"));
            WindowChrome.ApplyThemeBrushes(app);

            appState = new AppState();
            PumpUntilCompleted(appState.RefreshNowAsync(forceFull: true));
            PumpDispatcher(DispatcherPriority.Background);

            var overlayMetrics = new List<WidgetMetricKind>
            {
                WidgetMetricKind.BatteryPercent,
                WidgetMetricKind.BatteryPower,
                WidgetMetricKind.CpuUsage,
                WidgetMetricKind.RamUsage
            };
            var taskbarMetrics = new List<WidgetMetricKind>
            {
                WidgetMetricKind.BatteryPercent,
                WidgetMetricKind.BatteryPower,
                WidgetMetricKind.CpuUsage,
                WidgetMetricKind.RamUsage
            };

            // 1-3: Overlay Horizontal (Light 96 DPI, Dark 96 DPI, Dark 192 DPI / 200%)
            RenderOverlayPreview(app, appState, OverlayLayout.Horizontal, WidgetThemeMode.Light, 96, overlayMetrics, Path.Combine(outputDir, "overlay-horizontal-light.png"));
            RenderOverlayPreview(app, appState, OverlayLayout.Horizontal, WidgetThemeMode.Dark, 96, overlayMetrics, Path.Combine(outputDir, "overlay-horizontal-dark.png"));
            RenderOverlayPreview(app, appState, OverlayLayout.Horizontal, WidgetThemeMode.Dark, 192, overlayMetrics, Path.Combine(outputDir, "overlay-horizontal-200dpi.png"));

            // 4-5: Overlay Vertical (Light, Dark)
            RenderOverlayPreview(app, appState, OverlayLayout.Vertical, WidgetThemeMode.Light, 96, overlayMetrics, Path.Combine(outputDir, "overlay-vertical-light.png"));
            RenderOverlayPreview(app, appState, OverlayLayout.Vertical, WidgetThemeMode.Dark, 96, overlayMetrics, Path.Combine(outputDir, "overlay-vertical-dark.png"));

            // 6-7: Overlay Compact (Light, Dark)
            RenderOverlayPreview(app, appState, OverlayLayout.Compact, WidgetThemeMode.Light, 96, overlayMetrics, Path.Combine(outputDir, "overlay-compact-light.png"));
            RenderOverlayPreview(app, appState, OverlayLayout.Compact, WidgetThemeMode.Dark, 96, overlayMetrics, Path.Combine(outputDir, "overlay-compact-dark.png"));

            // 8-9: Taskbar Monitor composited onto realistic 48-DIP Windows 11 Light (#F3F3F3) / Dark (#202020) taskbar strip
            RenderTaskbarMonitorPreview(app, appState, isDark: false, taskbarMetrics, Path.Combine(outputDir, "taskbar-monitor-light.png"));
            RenderTaskbarMonitorPreview(app, appState, isDark: true, taskbarMetrics, Path.Combine(outputDir, "taskbar-monitor-dark.png"));

            // 10-11: Quick Panel / FlyoutWindow (Light, Dark)
            RenderQuickPanelPreview(app, appState, isDark: false, Path.Combine(outputDir, "quick-panel-light.png"));
            RenderQuickPanelPreview(app, appState, isDark: true, Path.Combine(outputDir, "quick-panel-dark.png"));

            // 12: GDI+ Tray Icons Grid (Light & Dark taskbar backgrounds at 1x and 2x zoom)
            RenderTrayIconsGrid(Path.Combine(outputDir, "tray-icons-grid.png"));

            string[] expectedFiles =
            [
                "overlay-horizontal-light.png",
                "overlay-horizontal-dark.png",
                "overlay-horizontal-200dpi.png",
                "overlay-vertical-light.png",
                "overlay-vertical-dark.png",
                "overlay-compact-light.png",
                "overlay-compact-dark.png",
                "taskbar-monitor-light.png",
                "taskbar-monitor-dark.png",
                "quick-panel-light.png",
                "quick-panel-dark.png",
                "tray-icons-grid.png"
            ];

            foreach (string fileName in expectedFiles)
            {
                string fullPath = Path.Combine(outputDir, fileName);
                if (!File.Exists(fullPath))
                    throw new InvalidOperationException($"Expected preview PNG was not created: {fullPath}");
                renderChecks++;

                long bytes = new FileInfo(fullPath).Length;
                if (bytes <= 1000)
                    throw new InvalidOperationException($"Preview PNG '{fileName}' is unexpectedly small ({bytes} bytes).");
                renderChecks++;

                using var bmp = new DrawingBitmap(fullPath);
                int distinctColors = CountDistinctVisibleColors(bmp);
                if (bmp.Width <= 0 || bmp.Height <= 0 || distinctColors < 4)
                    throw new InvalidOperationException($"Preview PNG '{fileName}' appears blank or uniform ({bmp.Width}x{bmp.Height}, distinctColors={distinctColors}).");
                renderChecks++;

                renderedManifest.Add((fileName, bmp.Width, bmp.Height, bytes, distinctColors));
            }
        }
        catch (Exception ex)
        {
            staError = ex;
        }
        finally
        {
            appState?.Dispose();
            if (!hadHostWidgetsJson && File.Exists(hostWidgetsPath))
            {
                try { File.Delete(hostWidgetsPath); } catch { }
            }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        }
    });

    staThread.SetApartmentState(ApartmentState.STA);
    staThread.IsBackground = false;
    staThread.Start();
    staThread.Join();

    if (staError is not null)
        throw new InvalidOperationException($"Off-screen visual render verification failed: {staError.Message}", staError);

    Console.WriteLine($"Rendered {renderedManifest.Count} off-screen UI previews to: {outputDir}");
    foreach (var item in renderedManifest)
        Console.WriteLine($"  - {item.FileName}: {item.Width}x{item.Height} px, {item.Bytes:N0} bytes ({item.DistinctColors} sampled colors)");

    return renderChecks;
}

static void LoadAppXamlResources(WpfApplication app, string appXamlPath)
{
    XDocument doc = XDocument.Load(appXamlPath);
    XNamespace wpfNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    XElement dictElement = doc.Descendants(wpfNs + "ResourceDictionary").First();
    var standalone = new XElement(dictElement);
    standalone.SetAttributeValue(XNamespace.Xmlns + "x", xNs.NamespaceName);
    var dict = (ResourceDictionary)XamlReader.Parse(standalone.ToString());
    app.Resources.MergedDictionaries.Add(dict);
}

static void ApplyExplicitThemeBrushes(WpfApplication app, bool dark)
{
    // Mirrors WindowChrome.ApplyThemeBrushes so off-screen Light and Dark renders are deterministic regardless of host OS theme.
#pragma warning disable WPF0001
    app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
    ResourceDictionary res = app.Resources;
    MediaColor accent = SystemParameters.WindowGlassColor;
    if (accent.A == 0) accent = MediaColor.FromRgb(0x00, 0x67, 0xC0);

    static void SetBrush(ResourceDictionary target, string key, MediaColor color)
    {
        var brush = new MediaSolidColorBrush(color);
        brush.Freeze();
        target[key] = brush;
    }

    if (dark)
    {
        MediaColor lightAccent = MediaColor.FromRgb(
            (byte)Math.Min(255, accent.R + (255 - accent.R) * 0.35),
            (byte)Math.Min(255, accent.G + (255 - accent.G) * 0.35),
            (byte)Math.Min(255, accent.B + (255 - accent.B) * 0.35));

        SetBrush(res, "AppFallbackBackgroundBrush", MediaColor.FromRgb(0x20, 0x20, 0x20));
        SetBrush(res, "FlyoutBackgroundBrush", MediaColor.FromArgb(0xF5, 0x24, 0x24, 0x24));
        SetBrush(res, "SurfaceCardBrush", MediaColor.FromArgb(0xB8, 0x2B, 0x2B, 0x2B));
        SetBrush(res, "SurfaceCardSubtleBrush", MediaColor.FromArgb(0x70, 0x2B, 0x2B, 0x2B));
        SetBrush(res, "CardBorderBrush", MediaColor.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
        SetBrush(res, "DividerBrush", MediaColor.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
        SetBrush(res, "ProgressTrackBrush", MediaColor.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        SetBrush(res, "PrimaryTextBrush", MediaColor.FromRgb(0xFF, 0xFF, 0xFF));
        SetBrush(res, "SecondaryTextBrush", MediaColor.FromArgb(0xB8, 0xFF, 0xFF, 0xFF));
        SetBrush(res, "TertiaryTextBrush", MediaColor.FromArgb(0x8A, 0xFF, 0xFF, 0xFF));
        SetBrush(res, "NavHoverBrush", MediaColor.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
        SetBrush(res, "NavSelectedBrush", MediaColor.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
        SetBrush(res, "BadgeBackgroundBrush", MediaColor.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        SetBrush(res, "ToggleTrackOffBrush", MediaColor.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
        SetBrush(res, "ToggleBorderOffBrush", MediaColor.FromArgb(0x9A, 0xFF, 0xFF, 0xFF));
        SetBrush(res, "ToggleThumbOffBrush", MediaColor.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
        SetBrush(res, "ToggleThumbOnBrush", MediaColor.FromRgb(0x00, 0x00, 0x00));
        SetBrush(res, "ChargingBrush", MediaColor.FromRgb(0x60, 0xCD, 0xFF));
        SetBrush(res, "ConservationBrush", MediaColor.FromRgb(0xF5, 0x9E, 0x0B));
        SetBrush(res, "StaleIndicatorBrush", MediaColor.FromRgb(0xFF, 0xB9, 0x00));
        SetBrush(res, "ErrorTextBrush", MediaColor.FromRgb(0xFF, 0x99, 0xA4));
        SetBrush(res, "AccentBrush", lightAccent);
    }
    else
    {
        SetBrush(res, "AppFallbackBackgroundBrush", MediaColor.FromRgb(0xF3, 0xF3, 0xF3));
        SetBrush(res, "FlyoutBackgroundBrush", MediaColor.FromArgb(0xF8, 0xF9, 0xF9, 0xF9));
        SetBrush(res, "SurfaceCardBrush", MediaColor.FromArgb(0xDC, 0xFF, 0xFF, 0xFF));
        SetBrush(res, "SurfaceCardSubtleBrush", MediaColor.FromArgb(0x88, 0xFF, 0xFF, 0xFF));
        SetBrush(res, "CardBorderBrush", MediaColor.FromArgb(0x18, 0x00, 0x00, 0x00));
        SetBrush(res, "DividerBrush", MediaColor.FromArgb(0x16, 0x00, 0x00, 0x00));
        SetBrush(res, "ProgressTrackBrush", MediaColor.FromArgb(0x1A, 0x00, 0x00, 0x00));
        SetBrush(res, "PrimaryTextBrush", MediaColor.FromRgb(0x1A, 0x1A, 0x1A));
        SetBrush(res, "SecondaryTextBrush", MediaColor.FromArgb(0x9E, 0x00, 0x00, 0x00));
        SetBrush(res, "TertiaryTextBrush", MediaColor.FromArgb(0x75, 0x00, 0x00, 0x00));
        SetBrush(res, "NavHoverBrush", MediaColor.FromArgb(0x0D, 0x00, 0x00, 0x00));
        SetBrush(res, "NavSelectedBrush", MediaColor.FromArgb(0x14, 0x00, 0x00, 0x00));
        SetBrush(res, "BadgeBackgroundBrush", MediaColor.FromArgb(0x0E, 0x00, 0x00, 0x00));
        SetBrush(res, "ToggleTrackOffBrush", MediaColor.FromArgb(0x08, 0x00, 0x00, 0x00));
        SetBrush(res, "ToggleBorderOffBrush", MediaColor.FromArgb(0x8A, 0x00, 0x00, 0x00));
        SetBrush(res, "ToggleThumbOffBrush", MediaColor.FromArgb(0x9E, 0x00, 0x00, 0x00));
        SetBrush(res, "ToggleThumbOnBrush", MediaColor.FromRgb(0xFF, 0xFF, 0xFF));
        SetBrush(res, "ChargingBrush", MediaColor.FromRgb(0x00, 0x67, 0xC0));
        SetBrush(res, "ConservationBrush", MediaColor.FromRgb(0xB4, 0x53, 0x09));
        SetBrush(res, "StaleIndicatorBrush", MediaColor.FromRgb(0x9D, 0x5D, 0x00));
        SetBrush(res, "ErrorTextBrush", MediaColor.FromRgb(0xC4, 0x2B, 0x1C));
        SetBrush(res, "AccentBrush", accent);
    }
}

static void RenderOverlayPreview(
    WpfApplication app,
    AppState state,
    OverlayLayout layout,
    WidgetThemeMode themeMode,
    double dpi,
    List<WidgetMetricKind> metrics,
    string outputPath)
{
    bool dark = themeMode == WidgetThemeMode.Dark;
    ApplyExplicitThemeBrushes(app, dark);

    var window = new DesktopWidgetWindow(state);
    window.ApplySettings(new WidgetSettingsData
    {
        OverlayLayout = layout,
        ThemeMode = themeMode,
        OverlayScale = 1.0,
        OverlayOpacity = 0.94,
        OverlayMetrics = metrics
    });

    var content = (UIElement)window.Content;
    window.Content = null;

    var backdrop = new Border
    {
        Background = new MediaSolidColorBrush(dark ? MediaColor.FromRgb(0x14, 0x19, 0x23) : MediaColor.FromRgb(0xDC, 0xE6, 0xF2)),
        Padding = new Thickness(16),
        DataContext = state,
        UseLayoutRounding = true,
        SnapsToDevicePixels = true,
        Child = content
    };
    ApplyInheritedTextStyle(app, backdrop);
    RenderElementToPng(backdrop, outputPath, dpi);
}

static void RenderTaskbarMonitorPreview(
    WpfApplication app,
    AppState state,
    bool isDark,
    List<WidgetMetricKind> metrics,
    string outputPath)
{
    ApplyExplicitThemeBrushes(app, isDark);

    var window = new TaskbarMonitorWindow(state);
    window.ApplySettings(new WidgetSettingsData
    {
        ThemeMode = isDark ? WidgetThemeMode.Dark : WidgetThemeMode.Light,
        TaskbarMetrics = metrics
    });

    var content = (FrameworkElement)window.Content;
    window.Content = null;
    content.VerticalAlignment = VerticalAlignment.Center;

    var stripPanel = new StackPanel
    {
        Orientation = WpfOrientation.Horizontal,
        VerticalAlignment = VerticalAlignment.Center
    };
    stripPanel.Children.Add(content);

    stripPanel.Children.Add(new Border
    {
        Width = 1,
        Height = 16,
        Margin = new Thickness(10, 0, 10, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Background = new MediaSolidColorBrush(isDark ? MediaColor.FromArgb(0x30, 0xFF, 0xFF, 0xFF) : MediaColor.FromArgb(0x28, 0x00, 0x00, 0x00))
    });

    var mockTrayClock = new TextBlock
    {
        Text = "Tray  12:00",
        FontSize = 11.5,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = new MediaSolidColorBrush(isDark ? MediaColor.FromArgb(0xB8, 0xFF, 0xFF, 0xFF) : MediaColor.FromArgb(0x9E, 0x00, 0x00, 0x00))
    };
    if (app.Resources["AppFont"] is MediaFontFamily font)
        mockTrayClock.FontFamily = font;
    stripPanel.Children.Add(mockTrayClock);

    // Realistic Windows 11 48-DIP taskbar strip (#F3F3F3 light / #202020 dark)
    var taskbarStrip = new Border
    {
        Height = 48,
        Background = new MediaSolidColorBrush(isDark ? MediaColor.FromRgb(0x20, 0x20, 0x20) : MediaColor.FromRgb(0xF3, 0xF3, 0xF3)),
        BorderBrush = new MediaSolidColorBrush(isDark ? MediaColor.FromRgb(0x36, 0x36, 0x36) : MediaColor.FromRgb(0xD8, 0xD8, 0xD8)),
        BorderThickness = new Thickness(0, 1, 0, 0),
        Padding = new Thickness(16, 0, 16, 0),
        DataContext = state,
        UseLayoutRounding = true,
        SnapsToDevicePixels = true,
        Child = stripPanel
    };
    ApplyInheritedTextStyle(app, taskbarStrip);
    RenderElementToPng(taskbarStrip, outputPath, dpi: 96);
}

static void RenderQuickPanelPreview(WpfApplication app, AppState state, bool isDark, string outputPath)
{
    ApplyExplicitThemeBrushes(app, isDark);

    var window = new FlyoutWindow(state);
    var content = (FrameworkElement)window.Content;
    window.Content = null;
    content.Width = 348;

    var host = new Border
    {
        Background = new MediaSolidColorBrush(isDark ? MediaColor.FromRgb(0x14, 0x18, 0x1F) : MediaColor.FromRgb(0xE5, 0xEA, 0xF0)),
        Padding = new Thickness(16),
        DataContext = state,
        UseLayoutRounding = true,
        SnapsToDevicePixels = true,
        Child = content
    };
    ApplyInheritedTextStyle(app, host);
    RenderElementToPng(host, outputPath, dpi: 96, constrainedWidth: 348 + 32);
}

static void ApplyInheritedTextStyle(WpfApplication app, FrameworkElement element)
{
    if (app.Resources["AppFont"] is MediaFontFamily appFont)
        TextElement.SetFontFamily(element, appFont);
    if (app.Resources["PrimaryTextBrush"] is System.Windows.Media.Brush fg)
        TextElement.SetForeground(element, fg);
    TextOptions.SetTextFormattingMode(element, TextFormattingMode.Ideal);
    TextOptions.SetTextRenderingMode(element, TextRenderingMode.ClearType);
}

static void RenderElementToPng(FrameworkElement element, string outputPath, double dpi, double constrainedWidth = double.PositiveInfinity)
{
    element.Measure(new WpfSize(constrainedWidth, double.PositiveInfinity));
    WpfSize size = element.DesiredSize;
    double width = Math.Max(1, Math.Ceiling(size.Width));
    double height = Math.Max(1, Math.Ceiling(size.Height));

    element.Arrange(new WpfRect(new WpfPoint(0, 0), new WpfSize(width, height)));
    element.UpdateLayout();
    PumpDispatcher(DispatcherPriority.Render);

    double scale = dpi / 96.0;
    int pixelWidth = Math.Max(1, (int)Math.Ceiling(width * scale));
    int pixelHeight = Math.Max(1, (int)Math.Ceiling(height * scale));

    var rtb = new RenderTargetBitmap(pixelWidth, pixelHeight, dpi, dpi, MediaPixelFormats.Pbgra32);
    rtb.Render(element);

    var encoder = new PngBitmapEncoder();
    encoder.Frames.Add(BitmapFrame.Create(rtb));
    using var stream = File.Create(outputPath);
    encoder.Save(stream);
}

static void RenderTrayIconsGrid(string outputPath)
{
    var variants = new (string Label, bool ShowPercent, double Percent, bool Loaded, bool Charging, bool Conservation)[]
    {
        ("0%", true, 0, true, false, false),
        ("42%", true, 42, true, false, false),
        ("82% Chg", true, 82, true, true, false),
        ("80% Cons", true, 80, true, false, true),
        ("100%", true, 100, true, false, false),
        ("Default", false, 0, false, false, false)
    };

    const int leftLabelWidth = 104;
    const int cellWidth = 112;
    const int rowHeight = 148;
    const int totalWidth = leftLabelWidth + cellWidth * 6 + 24;
    const int totalHeight = rowHeight * 2;

    using var canvas = new DrawingBitmap(totalWidth, totalHeight);
    using var g = DrawingGraphics.FromImage(canvas);
    g.TextRenderingHint = DrawingTextRenderingHint.ClearTypeGridFit;
    g.PixelOffsetMode = DrawingPixelOffsetMode.Half;

    using var headerFont = new DrawingFont("Segoe UI", 13f, DrawingFontStyle.Bold, DrawingGraphicsUnit.Pixel);
    using var labelFont = new DrawingFont("Segoe UI", 11f, DrawingFontStyle.Regular, DrawingGraphicsUnit.Pixel);
    using var subFont = new DrawingFont("Segoe UI", 10f, DrawingFontStyle.Regular, DrawingGraphicsUnit.Pixel);
    using var centerFmt = new DrawingStringFormat { Alignment = DrawingStringAlignment.Center, LineAlignment = DrawingStringAlignment.Center };

    var themes = new (string Name, bool Dark, DrawingColor Bg, DrawingColor Fg, DrawingColor Border)[]
    {
        ("Light\n#F3F3F3", false, DrawingColor.FromArgb(0xF3, 0xF3, 0xF3), DrawingColor.FromArgb(0x1A, 0x1A, 0x1A), DrawingColor.FromArgb(0xD2, 0xD2, 0xD2)),
        ("Dark\n#202020", true, DrawingColor.FromArgb(0x20, 0x20, 0x20), DrawingColor.FromArgb(0xF2, 0xF2, 0xF2), DrawingColor.FromArgb(0x3A, 0x3A, 0x3A))
    };

    for (int row = 0; row < themes.Length; row++)
    {
        var theme = themes[row];
        int y0 = row * rowHeight;

        using var bgBrush = new DrawingSolidBrush(theme.Bg);
        using var fgBrush = new DrawingSolidBrush(theme.Fg);
        using var borderPen = new DrawingPen(theme.Border, 1f);

        g.FillRectangle(bgBrush, new DrawingRectangle(0, y0, totalWidth, rowHeight));
        if (row > 0)
            g.DrawLine(borderPen, 0, y0, totalWidth, y0);

        g.DrawString(theme.Name, headerFont, fgBrush, new DrawingRectangleF(8, y0 + 28, leftLabelWidth - 16, 48), centerFmt);
        g.DrawString("1x (32px)\n2x (64px)", subFont, fgBrush, new DrawingRectangleF(8, y0 + 82, leftLabelWidth - 16, 40), centerFmt);

        for (int col = 0; col < variants.Length; col++)
        {
            var v = variants[col];
            int cx = leftLabelWidth + col * cellWidth;

            using DrawingBitmap icon = App.RenderTrayIconBitmap(v.ShowPercent, v.Percent, v.Loaded, v.Charging, v.Conservation, theme.Dark);

            // 1x native 32x32
            g.InterpolationMode = DrawingInterpolationMode.NearestNeighbor;
            g.DrawImage(icon, new DrawingRectangle(cx + (cellWidth - 32) / 2, y0 + 12, 32, 32));

            // 2x zoomed 64x64
            g.DrawImage(icon, new DrawingRectangle(cx + (cellWidth - 64) / 2, y0 + 52, 64, 64));

            // Label
            g.DrawString(v.Label, labelFont, fgBrush, new DrawingRectangleF(cx, y0 + 122, cellWidth, 20), centerFmt);
        }
    }

    canvas.Save(outputPath, DrawingImageFormat.Png);
}

static int CountDistinctVisibleColors(DrawingBitmap bmp)
{
    var colors = new HashSet<int>();
    int stepX = Math.Max(1, bmp.Width / 64);
    int stepY = Math.Max(1, bmp.Height / 64);
    for (int y = 0; y < bmp.Height; y += stepY)
    {
        for (int x = 0; x < bmp.Width; x += stepX)
        {
            DrawingColor c = bmp.GetPixel(x, y);
            if (c.A > 0)
                colors.Add((c.R << 16) | (c.G << 8) | c.B);
        }
    }
    return colors.Count;
}

static void PumpUntilCompleted(Task task)
{
    var frame = new DispatcherFrame();
    Exception? error = null;
    _ = task.ContinueWith(t =>
    {
        if (t.IsFaulted) error = t.Exception?.GetBaseException();
        frame.Continue = false;
    }, TaskScheduler.Default);
    Dispatcher.PushFrame(frame);
    if (error is not null) throw error;
}

static void PumpDispatcher(DispatcherPriority priority)
{
    var frame = new DispatcherFrame();
    Dispatcher.CurrentDispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
    Dispatcher.PushFrame(frame);
}
