using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using System.Collections.Concurrent;
using OpenVantage.Hardware;
using OpenVantage.Localization;

namespace OpenVantage.State;

public sealed class AppState : INotifyPropertyChanged, IDisposable
{
    public const string LenovoSystemUpdatePath = @"C:\Program Files (x86)\Lenovo\System Update\tvsu.exe";
    private static readonly TimeSpan RefreshTtl = TimeSpan.FromSeconds(2.5);

    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private CancellationTokenSource? _activeCts;
    private CancellationTokenSource? _brightnessCts;
    private DateTime _lastRefreshUtc = DateTime.MinValue;
    private bool _staticLoaded;
    private readonly EnergyDrvEventMonitor _monitor = new();
    private readonly BatteryPowerEstimator _estimator = new();
    private readonly DispatcherTimer _timer = new();
    private readonly Dictionary<long, (string Name, WidgetMetricKind[]? Metrics)> _consumers = new();
    private readonly HashSet<string> _failedFeatures = new();
    private readonly ConcurrentDictionary<string, Task> _pending = new();
    private long _nextConsumer;
    private int _writing;
    private bool _refreshAgain;
    private DateTimeOffset _lastSlow;
    private BatteryStaticInfo? _batteryStatic;

    private bool _disposed;

    public event PropertyChangedEventHandler? PropertyChanged;

    // Device & System Info (cached once)
    private string _deviceDisplayName = "ThinkBook";
    private string _manufacturer = "";
    private string _model = "";
    private string _bios = "";
    private string _biosDate = "";
    private string _lenovoServiceStatus = "Checking...";

    // Battery & Power
    private double _batteryPercent;
    private bool _powerOnline;
    private bool _charging;
    private uint _batteryCycles;
    private uint _fullCapacityMWh;
    private uint? _designCapacityMWh;
    private double _voltage;
    private double _chargeWatts;
    private double _dischargeWatts;
    private bool _conservationEnabled;
    private bool _rapidChargeEnabled;
    private bool _nightChargeSupported;
    private bool _nightChargeEnabled;
    private ThermalModeReading _thermalReading = new(false, null, 0, 0, 0, "Not loaded.");
    private PowerMode _powerMode = PowerMode.Balanced;
    private uint _gbmdRaw;

    // Display
    private int _displayWidth;
    private int _displayHeight;
    private int _refreshRate;
    private int[] _supportedRefreshRates = [];
    private int _brightness = 50;
    private bool _brightnessSupported;

    // Device / Input
    private int _keyboardBacklightLevel;
    private bool _keyboardBacklightSupported;
    private bool _backlightAutoDimSupported;
    private bool _backlightAutoDimEnabled;
    private bool _backlightReserveSupported;
    private bool _backlightReserveEnabled;
    private uint _touchpadRaw;
    private bool _touchpadControlSupported;
    private bool _touchpadEnabled;
    private string _touchpadDeviceId = "";
    private string _touchpadReadError = "";
    private uint _cameraRaw;
    private uint _fnLockRaw;
    private bool _fnLockSupported;
    private bool _fnLockEnabled;
    private bool _fnLockVerified;

    // Live System Metrics
    private double _cpuPercent;
    private double _ramUsedGB;
    private double _ramTotalGB;
    private double _driveFreeGB;
    private double _driveTotalGB;

    // UI Status
    private bool _hasLoadedOnce;
    private bool _isRefreshing;
    private string _errorMessage = "";
    private string _statusMessage = "";

    public AppState()
    {
        // Seed initial CPU timestamp without sleeping so the first async refresh computes an accurate delta.
        _ = SystemTelemetry.ReadCpuPercent(allowShortSample: false);
        WidgetSettings = SettingsStore.Load();
        SettingsStore.Changed += OnSettingsChanged;
        LocalizationManager.LanguageChanged += OnLanguageChanged;
        _monitor.SignalReceived += OnSignal;
        _timer.Tick += OnTick;
        AdjustCadence();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) =>
        RunOnUi(() => { if (!_disposed) OnPropertyChanged(""); });

    public bool HasLoadedOnce { get => _hasLoadedOnce; private set => SetField(ref _hasLoadedOnce, value); }
    public bool IsRefreshing { get => _isRefreshing; private set => SetField(ref _isRefreshing, value); }
    public string ErrorMessage { get => _errorMessage; set => SetField(ref _errorMessage, value); }
    public string StatusMessage { get => _statusMessage; set => SetField(ref _statusMessage, value); }

    public string DeviceDisplayName { get => _deviceDisplayName; private set => SetField(ref _deviceDisplayName, value); }
    public string Manufacturer { get => _manufacturer; private set => SetField(ref _manufacturer, value); }
    public string Model { get => _model; private set => SetField(ref _model, value); }
    public string Bios { get => _bios; private set => SetField(ref _bios, value); }
    public string BiosDate { get => _biosDate; private set => SetField(ref _biosDate, value); }
    public string LenovoServiceStatus { get => _lenovoServiceStatus; private set => SetField(ref _lenovoServiceStatus, value); }
    public bool HasSystemUpdate => File.Exists(LenovoSystemUpdatePath);

    public double BatteryPercent { get => _batteryPercent; private set => SetField(ref _batteryPercent, value); }
    public bool PowerOnline { get => _powerOnline; private set => SetField(ref _powerOnline, value); }
    public bool Charging { get => _charging; private set => SetField(ref _charging, value); }
    public uint BatteryCycles { get => _batteryCycles; private set => SetField(ref _batteryCycles, value); }
    public uint FullCapacityMWh { get => _fullCapacityMWh; private set => SetField(ref _fullCapacityMWh, value); }
    public uint? DesignCapacityMWh { get => _designCapacityMWh; private set => SetField(ref _designCapacityMWh, value); }
    public double Voltage { get => _voltage; private set => SetField(ref _voltage, value); }
    public double ChargeWatts { get => _chargeWatts; private set => SetField(ref _chargeWatts, value); }
    public double DischargeWatts { get => _dischargeWatts; private set => SetField(ref _dischargeWatts, value); }
    public bool ConservationEnabled { get => _conservationEnabled; private set => SetField(ref _conservationEnabled, value); }
    public bool RapidChargeEnabled { get => _rapidChargeEnabled; private set => SetField(ref _rapidChargeEnabled, value); }
    public bool NightChargeSupported { get => _nightChargeSupported; private set => SetField(ref _nightChargeSupported, value); }
    public bool NightChargeEnabled { get => _nightChargeEnabled; private set => SetField(ref _nightChargeEnabled, value); }
    public PowerMode PowerMode { get => _powerMode; private set => SetField(ref _powerMode, value); }
    public uint GbmdRaw { get => _gbmdRaw; private set => SetField(ref _gbmdRaw, value); }

    public int DisplayWidth { get => _displayWidth; private set => SetField(ref _displayWidth, value); }
    public int DisplayHeight { get => _displayHeight; private set => SetField(ref _displayHeight, value); }
    public int RefreshRate { get => _refreshRate; private set => SetField(ref _refreshRate, value); }
    public int[] SupportedRefreshRates { get => _supportedRefreshRates; private set => SetField(ref _supportedRefreshRates, value); }
    public int Brightness { get => _brightness; private set => SetField(ref _brightness, value); }
    public bool BrightnessSupported { get => _brightnessSupported; private set => SetField(ref _brightnessSupported, value); }

    public int KeyboardBacklightLevel { get => _keyboardBacklightLevel; private set => SetField(ref _keyboardBacklightLevel, value); }
    public bool KeyboardBacklightSupported { get => _keyboardBacklightSupported; private set => SetField(ref _keyboardBacklightSupported, value); }
    public bool BacklightAutoDimSupported { get => _backlightAutoDimSupported; private set => SetField(ref _backlightAutoDimSupported, value); }
    public bool BacklightAutoDimEnabled { get => _backlightAutoDimEnabled; private set => SetField(ref _backlightAutoDimEnabled, value); }
    public bool BacklightReserveSupported { get => _backlightReserveSupported; private set => SetField(ref _backlightReserveSupported, value); }
    public bool BacklightReserveEnabled { get => _backlightReserveEnabled; private set => SetField(ref _backlightReserveEnabled, value); }
    public uint TouchpadRaw { get => _touchpadRaw; private set => SetField(ref _touchpadRaw, value); }
    public bool TouchpadControlSupported { get => _touchpadControlSupported; private set => SetField(ref _touchpadControlSupported, value); }
    public bool TouchpadEnabled { get => _touchpadEnabled; private set => SetField(ref _touchpadEnabled, value); }
    public string TouchpadDeviceId { get => _touchpadDeviceId; private set => SetField(ref _touchpadDeviceId, value); }
    public string TouchpadReadError { get => _touchpadReadError; private set => SetField(ref _touchpadReadError, value); }
    public bool ThermalModeSupported => _thermalReading.Supported && _thermalReading.Mode is not null;
    public LenovoThermalMode? ThermalMode { get => _thermalReading.Mode; private set { _thermalReading = _thermalReading with { Mode = value }; OnPropertyChanged(); OnPropertyChanged(nameof(ThermalModeStatusText)); } }
    public bool ThermalModeVerified => HardwareVerificationService.IsVerified("thermal");
    public bool ThermalModeControlEnabled => HardwareVerificationService.IsTargetIdentity(Manufacturer, Model, Bios) && ThermalModeSupported && ThermalModeVerified;
    public string ThermalModeStatusText => !_thermalReading.Supported ? _thermalReading.Error ?? LocalizationManager.Get("Str_StatusUnavailable") : $"{_thermalReading.Mode?.ToString() ?? "Unknown"} · raw {_thermalReading.RawSetting} · capability 0x{_thermalReading.Capability:X} · dispatcher 0x{_thermalReading.DispatcherVersion:X}";
    public string ThermalModeVerificationText => !ThermalModeSupported ? LocalizationManager.Get("Str_Unsupported") : ThermalModeControlEnabled ? LocalizationManager.Get("Str_VerifiedOnHardware") : LocalizationManager.Get("Str_Needs21V0Verification");
    public uint CameraRaw { get => _cameraRaw; private set => SetField(ref _cameraRaw, value); }
    public uint FnLockRaw { get => _fnLockRaw; private set => SetField(ref _fnLockRaw, value); }
    public bool FnLockSupported { get => _fnLockSupported; private set => SetField(ref _fnLockSupported, value); }
    public bool FnLockEnabled { get => _fnLockEnabled; private set => SetField(ref _fnLockEnabled, value); }
    public bool FnLockVerified { get => _fnLockVerified; private set => SetField(ref _fnLockVerified, value); }
    public bool FnLockControlEnabled => HardwareVerificationService.IsTargetIdentity(Manufacturer, Model, Bios) && FnLockSupported && FnLockVerified;
    public bool AlwaysOnUsbSupported => EnergyDrv.ParseAlwaysOnUsbState(FnLockRaw).Supported;
    public bool AlwaysOnUsbEnabled => EnergyDrv.ParseAlwaysOnUsbState(FnLockRaw).Enabled;
    public bool AlwaysOnUsbVerified => HardwareVerificationService.IsVerified("usb");
    public bool AlwaysOnUsbControlEnabled => HardwareVerificationService.IsTargetIdentity(Manufacturer, Model, Bios) && AlwaysOnUsbSupported && AlwaysOnUsbVerified;

    public double CpuPercent { get => _cpuPercent; private set => SetField(ref _cpuPercent, value); }
    public double RamUsedGB { get => _ramUsedGB; private set => SetField(ref _ramUsedGB, value); }
    public double RamTotalGB { get => _ramTotalGB; private set => SetField(ref _ramTotalGB, value); }
    public double DriveFreeGB { get => _driveFreeGB; private set => SetField(ref _driveFreeGB, value); }
    public double DriveTotalGB { get => _driveTotalGB; private set => SetField(ref _driveTotalGB, value); }

    // Formatted presentation properties
    public string BatteryPercentText => HasLoadedOnce ? $"{BatteryPercent:F0}%" : "--";
    public string BatteryStateText
    {
        get
        {
            if (!HasLoadedOnce) return LocalizationManager.Get("Str_Loading");
            string source = PowerOnline ? LocalizationManager.Get("Str_Battery_PluggedIn") : LocalizationManager.Get("Str_Battery_OnBattery");
            string charge = Charging
                ? LocalizationManager.Get("Str_Battery_Charging")
                : (PowerOnline ? LocalizationManager.Get("Str_Battery_Idle") : LocalizationManager.Get("Str_Battery_Discharging"));
            double w = DischargeWatts > 0.05 ? DischargeWatts : ChargeWatts;
            return w > 0.05 ? $"{source} · {charge} · {w:F1} W" : $"{source} · {charge}";
        }
    }

    public string BatteryCyclesText => HasLoadedOnce ? LocalizationManager.Format("Str_Battery_CyclesValue", BatteryCycles) : "--";
    public string BatteryCyclesBannerText => LocalizationManager.Format("Str_Battery_CyclesPrefix", BatteryCyclesText);
    public string BatteryCapacityText
    {
        get
        {
            if (!HasLoadedOnce) return "--";
            if (DesignCapacityMWh is uint d && d > 0)
            {
                double health = FullCapacityMWh * 100d / d;
                return LocalizationManager.Format("Str_Battery_CapacityHealth", FullCapacityMWh, d, health);
            }
            return $"{FullCapacityMWh:N0} mWh";
        }
    }

    public string BatteryElectricalText => HasLoadedOnce
        ? LocalizationManager.Format("Str_Battery_Electrical", Voltage, ChargeWatts, DischargeWatts)
        : "--";

    public string CpuText => HasLoadedOnce ? $"{CpuPercent:F0}%" : "--";
    public string RamText => HasLoadedOnce ? $"{RamUsedGB:F1} / {RamTotalGB:F1} GB" : "--";
    public string MemoryBannerText => LocalizationManager.Format("Str_MemoryPrefix", RamText);
    public string DriveText => HasLoadedOnce ? LocalizationManager.Format("Str_Drive_Free", DriveFreeGB, DriveTotalGB) : "--";
    public string ResolutionText => DisplayWidth > 0 ? $"{DisplayWidth} × {DisplayHeight}" : "--";
    public string ResolutionBannerText => LocalizationManager.Format("Str_ResolutionPrefix", ResolutionText);
    public string RefreshRateText => RefreshRate > 0 ? $"{RefreshRate} Hz" : "--";
    public string BrightnessText => BrightnessSupported ? $"{Brightness}%" : LocalizationManager.Get("Str_Unsupported");

    public string PowerModeLabel => PowerMode switch
    {
        PowerMode.Battery => LocalizationManager.Get("Str_Power_Battery"),
        PowerMode.Balanced => LocalizationManager.Get("Str_Power_Balanced"),
        PowerMode.Performance => LocalizationManager.Get("Str_Power_Performance"),
        _ => LocalizationManager.Get("Str_Power_Balanced")
    };

    public string ConservationLabel => LocalizationManager.Get(ConservationEnabled ? "Str_On" : "Str_Off");
    public string TouchpadStatusText => !HasLoadedOnce
        ? LocalizationManager.Get("Str_Loading")
        : TouchpadReadError.Length > 0
            ? LocalizationManager.Format("Str_Touchpad_ReadError", TouchpadReadError)
            : !TouchpadControlSupported
                ? LocalizationManager.Get("Str_Touchpad_Unknown")
                : LocalizationManager.Get(TouchpadEnabled ? "Str_Enabled" : "Str_Disabled");
    public string CameraStatusText => LocalizationManager.Get(CameraRaw == 1 ? "Str_Enabled" : "Str_Disabled");
    public string FnLockStatusText => !HasLoadedOnce
        ? LocalizationManager.Get("Str_Loading")
        : !FnLockSupported
            ? LocalizationManager.Get("Str_FnLock_Unknown")
            : LocalizationManager.Get(FnLockEnabled ? "Str_On" : "Str_Off");
    public string AlwaysOnUsbStatusText => !HasLoadedOnce
        ? LocalizationManager.Get("Str_Loading")
        : !AlwaysOnUsbSupported
            ? LocalizationManager.Get("Str_Unsupported")
            : LocalizationManager.Get(AlwaysOnUsbEnabled ? "Str_On" : "Str_Off");
    public string HardwareDiagnosticsText => !HasLoadedOnce
        ? LocalizationManager.Get("Str_HwDiag_Loading")
        : $"GBMD {GbmdStatusText} · Touchpad 0x{TouchpadRaw:X8} · Camera 0x{CameraRaw:X8} · Fn Lock 0x{FnLockRaw:X8}";
    public string FnLockVerificationText => !FnLockSupported
        ? LocalizationManager.Get("Str_Unsupported")
        : FnLockControlEnabled ? LocalizationManager.Get("Str_VerifiedOnHardware") : LocalizationManager.Get("Str_Needs21V0Verification");
    public string AlwaysOnUsbVerificationText => !AlwaysOnUsbSupported
        ? LocalizationManager.Get("Str_Unsupported")
        : AlwaysOnUsbControlEnabled ? LocalizationManager.Get("Str_VerifiedOnHardware") : LocalizationManager.Get("Str_Needs21V0Verification");
    public string GbmdStatusText => $"0x{GbmdRaw:X8}";
    public string BiosSummaryText => string.IsNullOrEmpty(BiosDate) ? Bios : $"{Bios} ({BiosDate})";
    public string MachineSummaryText => string.IsNullOrEmpty(Model) ? DeviceDisplayName : $"{Manufacturer} {DeviceDisplayName} ({Model})";

    public WidgetSettingsStore SettingsStore { get; } = new();
    public WidgetSettingsData WidgetSettings { get; private set; }
    public CapabilityRegistry Capabilities { get; } = new();
    public BatteryPowerEstimate PowerEstimate { get; private set; } = new(null, null, null, null, 0, false, "");
    public DateTimeOffset? LastUpdatedUtc { get; private set; }
    public string? LastRefreshError { get; private set; }
    public bool IsDataStale => LastRefreshError is not null || LastUpdatedUtc is null || DateTimeOffset.UtcNow - LastUpdatedUtc > TimeSpan.FromSeconds(Math.Max(15, _timer.Interval.TotalSeconds * 3));
    public string LastUpdatedText => LastUpdatedUtc?.ToLocalTime().ToString("HH:mm:ss") ?? "--";
    public string LastUpdatedBannerText => LocalizationManager.Format("Str_LastUpdatedPrefix", LastUpdatedText);
    public bool IsBusyWriting => Volatile.Read(ref _writing) != 0;
    public string? BatteryManufacturer => _batteryStatic?.Manufacturer;
    public string? BatteryDeviceName => _batteryStatic?.DeviceName;
    public string? BatteryChemistry => _batteryStatic?.Chemistry;
    public double? BatteryHealthPercent => DesignCapacityMWh is > 0 && FullCapacityMWh > 0 && _batteryStatic?.IsRelativeCapacity == false ? FullCapacityMWh * 100d / DesignCapacityMWh.Value : null;
    public string BatteryManufacturerSummaryText => string.Join(" · ", new[] { BatteryManufacturer, BatteryDeviceName, BatteryChemistry }.Where(x => !string.IsNullOrWhiteSpace(x)));
    public double? SmoothedPowerWatts => PowerEstimate.SmoothedChargeWatts is double c ? c : PowerEstimate.SmoothedDischargeWatts is double d ? -d : PowerEstimate.Status == BatteryEtaStatus.Idle ? 0 : null;
    public string BatteryPowerCompactText => SmoothedPowerWatts is double watts ? watts.ToString("+0.0;-0.0;0.0", System.Globalization.CultureInfo.InvariantCulture) + "W" : "--";
    public string BatteryAvgPowerBannerText => LocalizationManager.Format("Str_Battery_AvgPower", BatteryPowerCompactText);
    public string BatteryEtaText => ConservationEnabled || IsDataStale ? "" : PowerEstimate.FormatEta();
    public string AdapterPowerText => LocalizationManager.Get("Str_AdapterPower_Unsupported");
    public string BatteryTemperatureText => LocalizationManager.Get("Str_BatteryTemp_Unavailable");
    public string EventMonitorStatusText => _monitor.StatusReason;

    public IDisposable AcquireConsumer(string name, WidgetMetricKind[]? requestedMetrics = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        long id = Interlocked.Increment(ref _nextConsumer);
        RunOnUi(() =>
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _consumers.Add(id, (name, requestedMetrics?.ToArray()));
            AdjustCadence();
        });
        _ = RefreshAsync();
        return new ConsumerLease(() => RunOnUi(() => { _consumers.Remove(id); AdjustCadence(); }));
    }
    private sealed class ConsumerLease(Action release) : IDisposable
    {
        private Action? _release = release;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
    private void AdjustCadence()
    {
        _timer.Stop();
        _timer.Interval = WidgetSettingsStore.GetRefreshInterval(WidgetSettings.RefreshPolicy, !PowerOnline, _consumers.Values.Any(c => !c.Name.Equals("Tray", StringComparison.OrdinalIgnoreCase)));
        if (!_disposed && _consumers.Count > 0) _timer.Start();
    }
    private void OnSettingsChanged(object? sender, WidgetSettingsData settings) => RunOnUi(() =>
    {
        WidgetSettings = settings;
        OnPropertyChanged(nameof(WidgetSettings));
        AdjustCadence();
    });
    private void OnTick(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(IsDataStale));
        _monitor.NotifyPeriodicFallback();
    }
    private void OnSignal(object? sender, HardwareEventSignal signal) => RunOnUi(() =>
    {
        if (_disposed) return;
        if (signal.Reason is HardwareEventReason.SystemResumed or HardwareEventReason.DisplayChanged)
        {
            BatteryWmi.InvalidateStaticCache();
            TouchpadControl.InvalidateCache();
            DisplayControl.InvalidateCache();
        }
        _ = RefreshAsync(signal.Reason != HardwareEventReason.PeriodicFallback);
    });
    public async Task RefreshNowAsync(bool forceFull = true)
    {
        await RefreshAsync(forceFull);
        await _refreshGate.WaitAsync();
        _refreshGate.Release();
    }
    public async Task<AppStateSnapshot> CreateSnapshot()
    {
        await RefreshAsync();
        await _refreshGate.WaitAsync();
        try
        {
            AppStateSnapshot? result = null;
            RunOnUi(() => result = new(LastUpdatedUtc, IsDataStale, LastRefreshError, BatteryPercent, PowerOnline, Charging, PowerEstimate, _batteryStatic, CpuPercent, RamUsedGB, RamTotalGB, RefreshRate, ThermalMode, Capabilities.Snapshot()));
            return result!;
        }
        finally { _refreshGate.Release(); }
    }

    private void UpdateCapabilities(IEnumerable<string> failed)
    {
        bool Verified(string feature)
        {
            try { return HardwareVerificationService.IsVerified(feature); }
            catch (Exception ex) { AppLogger.Default.Warning("Verification", "Could not read verification record.", ex); return false; }
        }
        FnLockVerified = Verified("fnlock");
        FeatureObservation Observe(string id, bool supported, bool write = false, string verification = "", string detail = "", bool verifiedOverride = false) =>
            new(id, id, id == FeatureIds.BatteryDetails ? "BatteryWmi" : "Windows/Lenovo", detail, true, supported, write, verifiedOverride || (verification.Length > 0 && Verified(verification)));
        FeatureObservation[] observations =
        [
            Observe(FeatureIds.ConservationMode, (GbmdRaw & 0x10000000) != 0, true, detail: "EnergyDrv 0x831020F8 GBMD bit 5", verifiedOverride: true),
            Observe(FeatureIds.RapidCharge, (GbmdRaw & 0x20000) != 0, true, "rapid"),
            Observe(FeatureIds.NightCharge, NightChargeSupported, true, "nightcharge", detail: "EnergyDrv 0x83102150 BNMC", verifiedOverride: true),
            Observe(FeatureIds.AlwaysOnUsb, AlwaysOnUsbSupported, true, "usb"),
            Observe(FeatureIds.WindowsPowerMode, true, true, "power"),
            Observe(FeatureIds.LenovoThermalMode, ThermalModeSupported, true, "thermal"),
            Observe(FeatureIds.RefreshRate, SupportedRefreshRates.Length > 0, true, "refresh"),
            Observe(FeatureIds.Brightness, BrightnessSupported, true, "brightness"),
            Observe(FeatureIds.KeyboardBacklight, KeyboardBacklightSupported, true, "backlight"),
            Observe(FeatureIds.KeyboardBacklightAutoDim, BacklightAutoDimSupported, true, "kbla", detail: "EnergyDrv 0x83102158 KBLA", verifiedOverride: true),
            Observe(FeatureIds.KeyboardBacklightReserve, BacklightReserveSupported, true, "kblr", detail: "EnergyDrv 0x83102154 KBLR", verifiedOverride: true),
            Observe(FeatureIds.FnLock, FnLockSupported, true, "fnlock"),
            Observe(FeatureIds.Touchpad, TouchpadControlSupported),
            Observe(FeatureIds.Camera, true),
            Observe(FeatureIds.AdapterPower, false, detail: AdapterPowerText),
            Observe(FeatureIds.BatteryDetails, _batteryStatic is not null, detail: BatteryManufacturerSummaryText + $" · {DesignCapacityMWh} mWh")
        ];
        foreach (var capability in CapabilityRegistry.EvaluateModelScoped(Manufacturer, Model, Bios, observations)) Capabilities.Update(capability);
        foreach (string id in failed)
        {
            var previous = Capabilities.Get(id)!;
            Capabilities.Update(previous with { State = FeatureSupportState.TransientFailure, Detail = LastRefreshError ?? "Read failed." });
        }
    }
    public async Task RefreshAsync(bool force = false, CancellationToken externalToken = default)
    {
        if (_disposed) return;
        if (!force && HasLoadedOnce && DateTime.UtcNow - _lastRefreshUtc < RefreshTtl) return;
        if (!await _refreshGate.WaitAsync(0, externalToken))
        {
            if (force) _refreshAgain = true;
            return;
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        _activeCts = cts;
        cts.CancelAfter(TimeSpan.FromSeconds(8));
        var failures = new ConcurrentDictionary<string, string>();
        var failedFeatures = new ConcurrentDictionary<string, byte>();
        bool slow = force || DateTimeOffset.UtcNow - _lastSlow > TimeSpan.FromSeconds(30);
        bool needMetrics = force;
        RunOnUi(() =>
        {
            IsRefreshing = true;
            slow |= _consumers.Values.Any(c => c.Name == "MainWindow");
            needMetrics |= _consumers.Count == 0 || _consumers.Values.Any(c => c.Name == "MainWindow" || c.Metrics is null || c.Metrics.Any(m => m is WidgetMetricKind.CpuUsage or WidgetMetricKind.RamUsage));
        });
        async Task Read<T>(string name, Func<T> read, Action<T> apply, params string[] features)
        {
            try
            {
                // Synchronous providers cannot be cancelled; retain pending tasks to bound orphaned reads.
                if (_pending.TryGetValue(name, out var previous) && !previous.IsCompleted)
                    throw new TimeoutException("Previous provider read is still pending.");
                Task<T> task = Task.Run(read);
                _pending[name] = task;
                _ = task.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                T value = await task.WaitAsync(cts.Token);
                if (!_disposed) RunOnUi(() =>
                {
                    apply(value);
                    foreach (string feature in features) _failedFeatures.Remove(feature);
                });
            }
            catch (Exception ex)
            {
                failures[name] = ex is OperationCanceledException ? "Read exceeded refresh deadline or was cancelled." : ex.Message;
                foreach (string feature in features) failedFeatures[feature] = 0;
                AppLogger.Default.Warning(name, failures[name]);
            }
        }
        try
        {
            DetailedBatteryReading? battery = null;
            var tasks = new List<Task>
            {
                Read("BatteryWmi", BatteryWmi.ReadDetailed, b =>
                {
                    battery = b;
                    BatteryPercent = b.Percentage; PowerOnline = b.PowerOnline; Charging = b.Charging;
                    BatteryCycles = b.Cycles; FullCapacityMWh = b.FullCapacityMWh; DesignCapacityMWh = b.DesignCapacityMWh;
                    Voltage = b.Voltage / 1000d; ChargeWatts = b.ChargeRate / 1000d; DischargeWatts = b.DischargeRate / 1000d;
                }, FeatureIds.BatteryDetails),
                Read("BatteryStatic", () => BatteryWmi.ReadStaticInfo() ?? throw new InvalidOperationException("Battery static details unavailable."), b => _batteryStatic = b, FeatureIds.BatteryDetails),
                Read("EnergyDrv", EnergyDrv.ReadAll, e =>
                {
                    GbmdRaw = e.BatteryMode; ConservationEnabled = (e.BatteryMode & EnergyDrv.ConservationBit) != 0;
                    RapidChargeEnabled = (e.BatteryMode & EnergyDrv.RapidChargeBit) != 0;
                    TouchpadRaw = e.Touchpad; CameraRaw = e.Camera; FnLockRaw = e.FnLockRaw;
                    FnLockSupported = (e.FnLockRaw & 0x200) != 0; FnLockEnabled = (e.FnLockRaw & 0x400) != 0;
                    KeyboardBacklightSupported = (e.KeyboardBacklightCapability & 1) != 0;
                    KeyboardBacklightLevel = (int)((e.KeyboardBacklightState >> 1) & 3);
                    NightChargeReading night = EnergyDrv.ParseNightCharge(e.NightChargeCapability, e.NightChargeState);
                    NightChargeSupported = night.Supported;
                    NightChargeEnabled = night.Enabled;
                    BacklightToggleReading autoDim = EnergyDrv.ParseBacklightToggle(e.BacklightAutoDimCapability, e.BacklightAutoDimState);
                    BacklightAutoDimSupported = autoDim.Supported;
                    BacklightAutoDimEnabled = autoDim.Enabled;
                    BacklightToggleReading reserve = EnergyDrv.ParseBacklightToggle(e.BacklightReserveCapability, e.BacklightReserveState);
                    BacklightReserveSupported = reserve.Supported;
                    BacklightReserveEnabled = reserve.Enabled;
                }, FeatureIds.ConservationMode, FeatureIds.RapidCharge, FeatureIds.NightCharge, FeatureIds.Camera, FeatureIds.FnLock, FeatureIds.AlwaysOnUsb, FeatureIds.KeyboardBacklight, FeatureIds.KeyboardBacklightAutoDim, FeatureIds.KeyboardBacklightReserve),
                Read("PowerMode", PowerModeControl.Get, p => PowerMode = p, FeatureIds.WindowsPowerMode),
                Read("ThermalMode", () =>
                {
                    var t = ThermalModeControl.Read();
                    if (t.Error is not null) throw new InvalidOperationException(t.Error);
                    return t;
                }, t => _thermalReading = t, FeatureIds.LenovoThermalMode),
                Read("Display", DisplayControl.ReadDisplayMode, d =>
                {
                    DisplayWidth = d.Width; DisplayHeight = d.Height; RefreshRate = d.RefreshRate;
                    if (!SupportedRefreshRates.SequenceEqual(d.SupportedRates)) SupportedRefreshRates = d.SupportedRates;
                }, FeatureIds.RefreshRate),
                Read("Brightness", DisplayControl.ReadBrightness, b => { BrightnessSupported = b.HasValue; if (b is int value) Brightness = value; }, FeatureIds.Brightness)
            };
            if (needMetrics) tasks.Add(Read("SystemTelemetry", () => (Cpu: SystemTelemetry.ReadCpuPercent(false), Ram: SystemTelemetry.ReadMemoryGB()), m =>
            { CpuPercent = m.Cpu; RamUsedGB = m.Ram.UsedGB; RamTotalGB = m.Ram.TotalGB; }));
            if (!_staticLoaded) tasks.Add(Read("SystemIdentity", SystemTelemetry.ReadStaticInfo, info =>
            {
                Manufacturer = info.Manufacturer; Model = info.Model; Bios = info.Bios; BiosDate = info.BiosDate;
                DeviceDisplayName = string.IsNullOrWhiteSpace(info.SystemFamily) ? info.Model : info.SystemFamily;
                _staticLoaded = true;
            }));
            if (slow)
            {
                tasks.Add(Read("Touchpad", TouchpadControl.Read, t =>
                {
                    TouchpadControlSupported = t.Supported; TouchpadEnabled = t.Enabled == true;
                    TouchpadDeviceId = t.DeviceId; TouchpadReadError = t.Error ?? "";
                }, FeatureIds.Touchpad));
                tasks.Add(Read("Drive", SystemTelemetry.ReadSystemDriveGB, d => { DriveFreeGB = d.FreeGB; DriveTotalGB = d.TotalGB; }));
                tasks.Add(Read("ServiceStatus", SystemTelemetry.ReadLenovoServiceStatus, status => LenovoServiceStatus = status));
                _lastSlow = DateTimeOffset.UtcNow;
            }
            await Task.WhenAll(tasks);
            RunOnUi(() =>
            {
                if (_disposed) return;
                if (battery is not null && !failedFeatures.ContainsKey(FeatureIds.ConservationMode))
                    PowerEstimate = _estimator.AddSample(battery.PowerOnline, battery.Charging, battery.Discharging, ConservationEnabled,
                        battery.ChargeRate / 1000d, battery.DischargeRate / 1000d, battery.RemainingCapacityMWh is uint remaining ? remaining : double.NaN, battery.FullCapacityMWh);
                _failedFeatures.UnionWith(failedFeatures.Keys);
                LastRefreshError = failures.IsEmpty
                    ? (_failedFeatures.Count == 0 ? null : LastRefreshError ?? "A subsystem is awaiting a successful refresh.")
                    : string.Join("; ", failures.Select(f => f.Key + ": " + f.Value));
                ErrorMessage = LastRefreshError ?? "";
                if (LastRefreshError is null) LastUpdatedUtc = DateTimeOffset.UtcNow;
                HasLoadedOnce = true;
                _lastRefreshUtc = DateTime.UtcNow;
                UpdateCapabilities(_failedFeatures);
                AdjustCadence();
                NotifyDerivedProperties();
                OnPropertyChanged("");
            });
        }
        catch (Exception ex)
        {
            AppLogger.Default.Error(nameof(AppState), "Refresh failed.", ex);
            RunOnUi(() => { LastRefreshError = ex.Message; ErrorMessage = ex.Message; OnPropertyChanged(nameof(IsDataStale)); });
        }
        finally
        {
            RunOnUi(() => IsRefreshing = false);
            if (ReferenceEquals(_activeCts, cts)) _activeCts = null;
            _refreshGate.Release();
            if (_refreshAgain && !_disposed) { _refreshAgain = false; _ = RefreshAsync(true); }
        }
    }

    public async Task SetConservationAsync(bool enabled)
    {
        await RunWriteAsync(() =>
        {
            uint state = EnergyDrv.SetConservation(enabled);
            NightChargeReading? night = null;
            try { night = EnergyDrv.ReadNightCharge(); } catch { }
            RunOnUi(() =>
            {
                GbmdRaw = state;
                ConservationEnabled = (state & EnergyDrv.ConservationBit) != 0;
                RapidChargeEnabled = (state & EnergyDrv.RapidChargeBit) != 0;
                if (night is not null)
                {
                    NightChargeSupported = night.Supported;
                    NightChargeEnabled = night.Enabled;
                }
                NotifyDerivedProperties();
            });
        });
    }

    public async Task SetNightChargeAsync(bool enabled)
    {
        await RunWriteAsync(() =>
        {
            NightChargeReading actual = EnergyDrv.SetNightCharge(enabled);
            uint gbmd = EnergyDrv.ReadBatteryMode();
            RunOnUi(() =>
            {
                NightChargeSupported = actual.Supported;
                NightChargeEnabled = actual.Enabled;
                GbmdRaw = gbmd;
                ConservationEnabled = (gbmd & EnergyDrv.ConservationBit) != 0;
                RapidChargeEnabled = (gbmd & EnergyDrv.RapidChargeBit) != 0;
                NotifyDerivedProperties();
            });
        });
    }

    public async Task SetBacklightAutoDimAsync(bool enabled)
    {
        await RunWriteAsync(() =>
        {
            BacklightToggleReading actual = EnergyDrv.SetBacklightAutoDim(enabled);
            RunOnUi(() =>
            {
                BacklightAutoDimSupported = actual.Supported;
                BacklightAutoDimEnabled = actual.Enabled;
                NotifyDerivedProperties();
            });
        });
    }

    public async Task SetBacklightReserveAsync(bool enabled)
    {
        await RunWriteAsync(() =>
        {
            BacklightToggleReading actual = EnergyDrv.SetBacklightReserve(enabled);
            RunOnUi(() =>
            {
                BacklightReserveSupported = actual.Supported;
                BacklightReserveEnabled = actual.Enabled;
                NotifyDerivedProperties();
            });
        });
    }

    public async Task SetRapidChargeAsync(bool enabled)
    {
        await RunWriteAsync(() =>
        {
            uint state = EnergyDrv.SetRapidCharge(enabled);
            RunOnUi(() =>
            {
                GbmdRaw = state;
                ConservationEnabled = (state & EnergyDrv.ConservationBit) != 0;
                RapidChargeEnabled = (state & EnergyDrv.RapidChargeBit) != 0;
                NotifyDerivedProperties();
            });
        });
    }

    public async Task SetPowerModeAsync(PowerMode mode)
    {
        await RunWriteAsync(() =>
        {
            PowerModeControl.Set(mode);
            PowerMode actual = PowerModeControl.Get();
            RunOnUi(() =>
            {
                PowerMode = actual;
                NotifyDerivedProperties();
            });
        });
    }

    public async Task SetRefreshRateAsync(int hz)
    {
        await RunWriteAsync(() =>
        {
            DisplayControl.SetRefreshRate(hz);
            int actual = DisplayControl.CurrentRefreshRate();
            RunOnUi(() =>
            {
                RefreshRate = actual;
                NotifyDerivedProperties();
            });
        });
    }

    public async Task SetBacklightLevelAsync(int level)
    {
        await RunWriteAsync(() =>
        {
            uint state = EnergyDrv.SetBacklightLevel(level);
            RunOnUi(() =>
            {
                KeyboardBacklightLevel = (int)((state >> 1) & 0x3);
                NotifyDerivedProperties();
            });
        });
    }

    public async Task SetFnLockAsync(bool enabled)
    {
        if (!FnLockControlEnabled)
        {
            ErrorMessage = "Fn Lock control requires a successful developer hardware verification first.";
            return;
        }
        await RunWriteAsync(() =>
        {
            if (!HardwareVerificationService.IsVerified("fnlock"))
                throw new InvalidOperationException("Fn Lock control requires a current successful verification record.");
            if (!HardwareVerificationService.IsTargetIdentity(Manufacturer, Model, Bios))
                throw new InvalidOperationException($"Fn Lock control requires Lenovo 21V0 with a reported BIOS version; found {Manufacturer} {Model} / {Bios}.");
            FnLockReading actual = EnergyDrv.SetFnLock(enabled);
            if (actual.Enabled != enabled)
                throw new InvalidOperationException($"Fn Lock readback mismatch: expected {(enabled ? "On" : "Off")}, raw 0x{actual.Raw:X8}.");
            RunOnUi(() =>
            {
                FnLockRaw = actual.Raw;
                FnLockSupported = actual.Supported;
                FnLockEnabled = actual.Enabled;
                NotifyDerivedProperties();
            });
        });
    }

    public async Task SetAlwaysOnUsbAsync(bool enabled)
    {
        if (!AlwaysOnUsbControlEnabled)
        {
            ErrorMessage = "Always-On USB control requires a successful developer hardware verification first.";
            return;
        }
        await RunWriteAsync(() =>
        {
            if (!HardwareVerificationService.IsTargetIdentity(Manufacturer, Model, Bios))
                throw new InvalidOperationException($"Always-On USB control requires Lenovo 21V0 with a reported BIOS version; found {Manufacturer} {Model} / {Bios}.");
            if (!HardwareVerificationService.IsVerified("usb"))
                throw new InvalidOperationException("Always-On USB control requires a current successful verification record.");
            AlwaysOnUsbReading actual = EnergyDrv.SetAlwaysOnUsb(enabled);
            if (!actual.Supported || actual.Enabled != enabled)
                throw new InvalidOperationException($"Always-On USB readback mismatch: expected {(enabled ? "Enabled" : "Disabled")}, raw 0x{actual.Raw:X8}.");
            RunOnUi(() =>
            {
                FnLockRaw = actual.Raw;
                NotifyDerivedProperties();
            });
        });
    }

    public async Task SetThermalModeAsync(LenovoThermalMode mode)
    {
        if (!ThermalModeControlEnabled)
        {
            ErrorMessage = "Thermal mode control requires a successful hardware verification first.";
            return;
        }
        await RunWriteAsync(() =>
        {
            if (!HardwareVerificationService.IsVerified("thermal"))
                throw new InvalidOperationException("Thermal mode control requires a current successful verification record.");
            if (!HardwareVerificationService.IsTargetIdentity(Manufacturer, Model, Bios))
                throw new InvalidOperationException($"Thermal mode control requires Lenovo 21V0 with a reported BIOS version; found {Manufacturer} {Model} / {Bios}.");
            ThermalModeReading actual = ThermalModeControl.Set(mode);
            if (!actual.Supported || actual.Mode != mode)
                throw new InvalidOperationException($"Thermal mode readback mismatch; expected {mode}.");
            RunOnUi(() =>
            {
                _thermalReading = actual;
                NotifyDerivedProperties();
            });
        });
    }

    public void SetBrightnessDebounced(int value)
    {
        int clamped = Math.Clamp(value, 0, 100);
        Brightness = clamped;
        OnPropertyChanged(nameof(BrightnessText));

        _brightnessCts?.Cancel();
        _brightnessCts?.Dispose();
        var cts = new CancellationTokenSource();
        _brightnessCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(70, cts.Token);
                await RunWriteAsync(() => DisplayControl.SetBrightness(clamped));
                RunOnUi(() => ErrorMessage = "");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                RunOnUi(() => ErrorMessage = ex.Message);
            }
        });
    }

    private async Task RunWriteAsync(Action hardwareWrite)
    {
        if (_disposed || Interlocked.CompareExchange(ref _writing, 1, 0) != 0) return;
        RunOnUi(() => OnPropertyChanged(nameof(IsBusyWriting)));
        try
        {
            RunOnUi(() => { ErrorMessage = ""; StatusMessage = ""; });
            await Task.Run(hardwareWrite);
            _lastRefreshUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            RunOnUi(() => ErrorMessage = ex.Message);
            AppLogger.Default.Error("HardwareWrite", "Write failed.", ex);
            await RefreshAsync(force: true);
        }
        finally { Interlocked.Exchange(ref _writing, 0); RunOnUi(() => OnPropertyChanged(nameof(IsBusyWriting))); }
    }

    private void NotifyDerivedProperties()
    {
        OnPropertyChanged(nameof(BatteryPercentText));
        OnPropertyChanged(nameof(BatteryStateText));
        OnPropertyChanged(nameof(BatteryCyclesText));
        OnPropertyChanged(nameof(BatteryCapacityText));
        OnPropertyChanged(nameof(BatteryElectricalText));
        OnPropertyChanged(nameof(CpuText));
        OnPropertyChanged(nameof(RamText));
        OnPropertyChanged(nameof(DriveText));
        OnPropertyChanged(nameof(ResolutionText));
        OnPropertyChanged(nameof(RefreshRateText));
        OnPropertyChanged(nameof(BrightnessText));
        OnPropertyChanged(nameof(PowerModeLabel));
        OnPropertyChanged(nameof(ConservationLabel));
        OnPropertyChanged(nameof(TouchpadStatusText));
        OnPropertyChanged(nameof(ThermalMode));
        OnPropertyChanged(nameof(ThermalModeSupported));
        OnPropertyChanged(nameof(ThermalModeVerified));
        OnPropertyChanged(nameof(ThermalModeControlEnabled));
        OnPropertyChanged(nameof(ThermalModeStatusText));
        OnPropertyChanged(nameof(ThermalModeVerificationText));
        OnPropertyChanged(nameof(CameraStatusText));
        OnPropertyChanged(nameof(FnLockStatusText));
        OnPropertyChanged(nameof(AlwaysOnUsbSupported));
        OnPropertyChanged(nameof(AlwaysOnUsbEnabled));
        OnPropertyChanged(nameof(AlwaysOnUsbVerified));
        OnPropertyChanged(nameof(AlwaysOnUsbControlEnabled));
        OnPropertyChanged(nameof(AlwaysOnUsbStatusText));
        OnPropertyChanged(nameof(AlwaysOnUsbVerificationText));
        OnPropertyChanged(nameof(HardwareDiagnosticsText));
        OnPropertyChanged(nameof(FnLockVerificationText));
        OnPropertyChanged(nameof(FnLockControlEnabled));
        OnPropertyChanged(nameof(GbmdStatusText));
        OnPropertyChanged(nameof(BiosSummaryText));
        OnPropertyChanged(nameof(MachineSummaryText));
        OnPropertyChanged(nameof(PowerEstimate));
        OnPropertyChanged(nameof(LastUpdatedUtc));
        OnPropertyChanged(nameof(LastUpdatedText));
        OnPropertyChanged(nameof(IsDataStale));
        OnPropertyChanged(nameof(BatteryManufacturer));
        OnPropertyChanged(nameof(BatteryDeviceName));
        OnPropertyChanged(nameof(BatteryChemistry));
        OnPropertyChanged(nameof(BatteryHealthPercent));
        OnPropertyChanged(nameof(BatteryManufacturerSummaryText));
        OnPropertyChanged(nameof(SmoothedPowerWatts));
        OnPropertyChanged(nameof(BatteryPowerCompactText));
        OnPropertyChanged(nameof(BatteryEtaText));
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.Invoke(action);
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        SettingsStore.Changed -= OnSettingsChanged;
        LocalizationManager.LanguageChanged -= OnLanguageChanged;
        _monitor.SignalReceived -= OnSignal;
        _monitor.Dispose();
        _activeCts?.Cancel();

        _brightnessCts?.Cancel();
        _brightnessCts?.Dispose();

    }
}


public sealed record AppStateSnapshot(DateTimeOffset? LastUpdatedUtc, bool IsDataStale, string? LastRefreshError,
    double BatteryPercent, bool PowerOnline, bool Charging, BatteryPowerEstimate PowerEstimate,
    BatteryStaticInfo? BatteryStaticInfo, double CpuPercent, double RamUsedGB, double RamTotalGB,
    int RefreshRate, LenovoThermalMode? ThermalMode, IReadOnlyDictionary<string, FeatureCapability> Capabilities);
