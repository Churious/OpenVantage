using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.Win32;
using OpenVantage.Hardware;
using OpenVantage.Localization;
using OpenVantage.State;
using OpenVantage.UI;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;
using MediaFontFamily = System.Windows.Media.FontFamily;
using WpfApplication = System.Windows.Application;
using WpfButton = System.Windows.Controls.Button;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfControl = System.Windows.Controls.Control;
using WpfEllipse = System.Windows.Shapes.Ellipse;
using WpfListBox = System.Windows.Controls.ListBox;
using WpfMessageBox = System.Windows.MessageBox;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfProgressBar = System.Windows.Controls.ProgressBar;

namespace OpenVantage;

public sealed class WidgetMetricListItem : INotifyPropertyChanged
{
    private bool _isSelected;

    public WidgetMetricKind Kind { get; }
    public string Label { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public WidgetMetricListItem(WidgetMetricKind kind, string label, bool isSelected)
    {
        Kind = kind;
        Label = label;
        _isSelected = isSelected;
    }
}

public partial class MainWindow : Window
{
    private static readonly SolidColorBrush DarkTaskbarPreviewBg = CreateFrozenBrush(MediaColor.FromRgb(0x1C, 0x1C, 0x1C));
    private static readonly SolidColorBrush LightTaskbarPreviewBg = CreateFrozenBrush(MediaColor.FromRgb(0xEE, 0xEE, 0xEE));
    private static readonly SolidColorBrush DarkTaskbarPreviewLabel = CreateFrozenBrush(MediaColor.FromArgb(0x96, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightTaskbarPreviewLabel = CreateFrozenBrush(MediaColor.FromArgb(0x88, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush DarkTaskbarPreviewDivider = CreateFrozenBrush(MediaColor.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightTaskbarPreviewDivider = CreateFrozenBrush(MediaColor.FromArgb(0x22, 0x00, 0x00, 0x00));

    private static SolidColorBrush CreateFrozenBrush(MediaColor color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static (WidgetMetricKind Kind, string Label)[] GetCanonicalWidgetMetrics() =>
    [
        (WidgetMetricKind.BatteryPercent, LocalizationManager.Get("Str_Metric_BatteryPercent")),
        (WidgetMetricKind.BatteryPower, LocalizationManager.Get("Str_Metric_BatteryPower")),
        (WidgetMetricKind.BatteryEta, LocalizationManager.Get("Str_Metric_BatteryEta")),
        (WidgetMetricKind.CpuUsage, LocalizationManager.Get("Str_Metric_CpuUsage")),
        (WidgetMetricKind.RamUsage, LocalizationManager.Get("Str_Metric_RamUsage")),
        (WidgetMetricKind.RefreshRate, LocalizationManager.Get("Str_Metric_RefreshRate")),
        (WidgetMetricKind.ThermalMode, LocalizationManager.Get("Str_Metric_ThermalMode"))
    ];

    private readonly AppState _state;
    private readonly HardwareVerificationService _verification = new();
    private readonly List<LenovoUpdateItem> _allUpdateItems = [];
    private readonly ObservableCollection<LenovoUpdateItem> _updateItems = [];
    private readonly ObservableCollection<WidgetMetricListItem> _overlayMetricItems = [];
    private readonly ObservableCollection<WidgetMetricListItem> _taskbarMetricItems = [];

    private IDisposable? _mainWindowConsumer;
    private bool _syncingUi;
    private bool _closed;
    private bool _hasCheckedUpdates;
    private int[] _populatedRates = [];
    private bool _verificationRunning;
    private CancellationTokenSource? _updatesCts;
    private CancellationTokenSource? _downloadCts;
    private CancellationTokenSource? _diagnosticsCts;

    public MainWindow(AppState state)
    {
        _state = state;
        DataContext = _state;
        InitializeComponent();

        UpdateItemsControl.ItemsSource = _updateItems;
        OverlayMetricsList.ItemsSource = _overlayMetricItems;
        TaskbarMetricsList.ItemsSource = _taskbarMetricItems;

        PopulateStaticChoices();
        PopulateMonitorChoices();
        LoadAutomationControls();
        LoadVerificationHistory();
        SyncInteractiveControls();
        SyncWidgetSettings();
        UpdateUpdatesFilterSummary();

        _state.PropertyChanged += OnStatePropertyChanged;
        _state.SettingsStore.Changed += OnWidgetSettingsStoreChanged;
        LocalizationManager.LanguageChanged += OnLanguageChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        SourceInitialized += (_, _) => WindowChrome.ApplyBackdrop(this, isFlyout: false);
        Loaded += OnLoaded;
        IsVisibleChanged += OnVisibleChanged;
        StateChanged += OnWindowStateChanged;
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            _closed = true;
            ReleaseMainWindowConsumer();
            _updatesCts?.Cancel();
            _downloadCts?.Cancel();
            _diagnosticsCts?.Cancel();
            _state.PropertyChanged -= OnStatePropertyChanged;
            _state.SettingsStore.Changed -= OnWidgetSettingsStoreChanged;
            LocalizationManager.LanguageChanged -= OnLanguageChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        };
    }

    private void OnLanguageChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed || !IsInitialized) return;
            PopulateStaticChoices();
            PopulateMonitorChoices();
            LoadAutomationControls();
            SyncInteractiveControls();
            _overlayMetricItems.Clear();
            _taskbarMetricItems.Clear();
            SyncWidgetSettings();
            UpdateUpdatesFilterSummary();
        });

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _syncingUi = true;
        try
        {
            StartupToggle.IsChecked = StartupSettings.StartWithWindows;
            MinimizedToggle.IsChecked = StartupSettings.StartMinimized;
        }
        finally
        {
            _syncingUi = false;
        }

        SyncWidgetSettings();
        UpdateMainWindowConsumer();
        _ = _state.RefreshAsync(force: !_state.HasLoadedOnce);
    }

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UpdateMainWindowConsumer();
        if (IsVisible)
        {
            SyncWidgetSettings();
            _ = _state.RefreshAsync(force: false);
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdateMainWindowConsumer();

    private void UpdateMainWindowConsumer()
    {
        if (!_closed && IsVisible && WindowState != WindowState.Minimized)
        {
            _mainWindowConsumer ??= _state.AcquireConsumer("MainWindow");
        }
        else
        {
            ReleaseMainWindowConsumer();
        }
    }

    private void ReleaseMainWindowConsumer()
    {
        _mainWindowConsumer?.Dispose();
        _mainWindowConsumer = null;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (WpfApplication.Current is App app && !app.IsQuitting)
        {
            e.Cancel = true;
            Hide();
            ShowInTaskbar = false;
            ReleaseMainWindowConsumer();
        }
    }

    public void RefreshBackdrop()
    {
        WindowChrome.ApplyBackdrop(this, isFlyout: false);
        UpdateWidgetPreview();
    }

    public void SyncWidgetSettings()
    {
        if (!IsInitialized) return;

        WidgetSettingsData settings = _state.WidgetSettings.Normalize();
        _syncingUi = true;
        try
        {
            WidgetOverlayEnabledToggle.IsChecked = settings.DesktopOverlayEnabled;
            WidgetTaskbarEnabledToggle.IsChecked = settings.TaskbarMonitorEnabled;
            WidgetTrayPercentToggle.IsChecked = settings.TrayIconShowsBatteryPercent;

            SelectTag(OverlayLayoutCombo, settings.OverlayLayout.ToString());
            OverlayLayoutHintText.Text = LocalizationManager.Get(settings.OverlayLayout == OverlayLayout.Compact
                ? "Str_Widgets_LayoutCompactHint"
                : "Str_Widgets_LayoutDesc");

            SelectTag(WidgetThemeCombo, settings.ThemeMode.ToString());
            SelectTag(AppLanguageCombo, settings.Language.ToString());

            if (Math.Abs(OverlayScaleSlider.Value - settings.OverlayScale) >= 0.005)
                OverlayScaleSlider.Value = settings.OverlayScale;
            OverlayScaleValueText.Text = $"{Math.Round(settings.OverlayScale * 100):F0}%";

            if (Math.Abs(OverlayOpacitySlider.Value - settings.OverlayOpacity) >= 0.005)
                OverlayOpacitySlider.Value = settings.OverlayOpacity;
            OverlayOpacityValueText.Text = $"{Math.Round(settings.OverlayOpacity * 100):F0}%";

            if (Math.Abs(OverlayCornerRadiusSlider.Value - settings.OverlayCornerRadius) >= 0.5)
                OverlayCornerRadiusSlider.Value = settings.OverlayCornerRadius;
            OverlayCornerRadiusValueText.Text = $"{settings.OverlayCornerRadius:F0} px";

            SelectMonitorTag(settings.PreferredMonitorDevice);
            SelectTag(OverlayCornerSnapCombo, settings.OverlayCornerSnap.ToString());

            OverlayTopmostToggle.IsChecked = settings.OverlayTopmost;
            OverlayLockPositionToggle.IsChecked = settings.OverlayLockPosition;
            OverlaySnapToEdgesToggle.IsChecked = settings.OverlaySnapToEdges;
            OverlayAutoHideFullscreenToggle.IsChecked = settings.OverlayAutoHideFullscreen;
            OverlayClickThroughToggle.IsChecked = settings.OverlayClickThrough;
            QuickPanelPinnedToggle.IsChecked = settings.QuickPanelPinned;

            SelectTag(RefreshPolicyCombo, settings.RefreshPolicy.ToString());

            SyncMetricList(_overlayMetricItems, OverlayMetricsList, settings.OverlayMetrics);
            SyncMetricList(_taskbarMetricItems, TaskbarMetricsList, settings.TaskbarMetrics);
            UpdateMetricReorderButtons();

            if (WpfApplication.Current is App app)
                TaskbarMonitorStatusText.Text = app.GetTaskbarMonitorStatus();
        }
        finally
        {
            _syncingUi = false;
        }

        UpdateWidgetPreview();
    }

    private void OnWidgetSettingsStoreChanged(object? sender, WidgetSettingsData settings) =>
        Dispatcher.BeginInvoke(SyncWidgetSettings);

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            PopulateMonitorChoices();
            SyncWidgetSettings();
        });

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;

        // Pure in-memory view switch (< 5ms): never block UI thread with hardware queries.
        OverviewPage.Visibility = sender == NavOverview ? Visibility.Visible : Visibility.Collapsed;
        PowerPage.Visibility = sender == NavPower ? Visibility.Visible : Visibility.Collapsed;
        DisplayPage.Visibility = sender == NavDisplay ? Visibility.Visible : Visibility.Collapsed;
        DevicePage.Visibility = sender == NavDevice ? Visibility.Visible : Visibility.Collapsed;
        WidgetsPage.Visibility = sender == NavWidgets ? Visibility.Visible : Visibility.Collapsed;
        UpdatesPage.Visibility = sender == NavUpdates ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = sender == NavSettings ? Visibility.Visible : Visibility.Collapsed;
        MainScrollViewer.ScrollToTop();

        if (sender == NavWidgets)
        {
            PopulateMonitorChoices();
            SyncWidgetSettings();
            _ = _state.RefreshAsync(force: false);
        }
        else if (sender == NavSettings)
        {
            _ = RefreshVerificationStatesAsync();
        }
        else
        {
            _ = _state.RefreshAsync(force: false);
        }
    }

    private void OnStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppState.ErrorMessage))
        {
            ErrorBanner.Visibility = string.IsNullOrWhiteSpace(_state.ErrorMessage) ? Visibility.Collapsed : Visibility.Visible;
            return;
        }

        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName is nameof(AppState.SupportedRefreshRates)
            or nameof(AppState.RefreshRate)
            or nameof(AppState.PowerMode)
            or nameof(AppState.ConservationEnabled)
            or nameof(AppState.RapidChargeEnabled)
            or nameof(AppState.NightChargeSupported)
            or nameof(AppState.NightChargeEnabled)
            or nameof(AppState.Brightness)
            or nameof(AppState.KeyboardBacklightLevel)
            or nameof(AppState.BacklightAutoDimSupported)
            or nameof(AppState.BacklightAutoDimEnabled)
            or nameof(AppState.BacklightReserveSupported)
            or nameof(AppState.BacklightReserveEnabled)
            or nameof(AppState.FnLockEnabled)
            or nameof(AppState.FnLockControlEnabled)
            or nameof(AppState.AlwaysOnUsbEnabled)
            or nameof(AppState.AlwaysOnUsbControlEnabled)
            or nameof(AppState.TouchpadEnabled)
            or nameof(AppState.ThermalMode)
            or nameof(AppState.ThermalModeControlEnabled)
            or nameof(AppState.BatteryEtaText)
            or nameof(AppState.HasLoadedOnce))
        {
            SyncInteractiveControls();
        }

        if (WidgetsPage.Visibility == Visibility.Visible
            && (string.IsNullOrEmpty(e.PropertyName)
                || e.PropertyName is nameof(AppState.BatteryPercent)
                or nameof(AppState.BatteryPowerCompactText)
                or nameof(AppState.BatteryEtaText)
                or nameof(AppState.Charging)
                or nameof(AppState.PowerOnline)
                or nameof(AppState.ConservationEnabled)
                or nameof(AppState.CpuPercent)
                or nameof(AppState.RamUsedGB)
                or nameof(AppState.RamTotalGB)
                or nameof(AppState.RefreshRate)
                or nameof(AppState.ThermalMode)
                or nameof(AppState.IsDataStale)
                or nameof(AppState.HasLoadedOnce)))
        {
            UpdateWidgetPreview();
        }
    }

    private void PopulateStaticChoices()
    {
        _syncingUi = true;
        try
        {
            foreach (var box in new[] { OverviewPowerCombo, PowerModeCombo })
            {
                box.Items.Clear();
                box.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_Power_Battery"), Tag = nameof(PowerMode.Battery) });
                box.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_Power_Balanced"), Tag = nameof(PowerMode.Balanced) });
                box.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_Power_Performance"), Tag = nameof(PowerMode.Performance) });
            }

            foreach (var box in new[] { AcPowerCombo, BatteryPowerCombo })
            {
                box.Items.Clear();
                box.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_NoChange"), Tag = "" });
                box.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_Power_Battery"), Tag = nameof(PowerMode.Battery) });
                box.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_Power_Balanced"), Tag = nameof(PowerMode.Balanced) });
                box.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_Power_Performance"), Tag = nameof(PowerMode.Performance) });
            }

            foreach (var box in new[] { AcBacklightCombo, BatteryBacklightCombo })
            {
                box.Items.Clear();
                box.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_NoChange"), Tag = "-1" });
                box.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_BacklightOff"), Tag = "0" });
                box.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_BacklightLow"), Tag = "1" });
                box.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_BacklightHigh"), Tag = "2" });
            }

            foreach (var box in new[] { AcThermalCombo, BatteryThermalCombo })
            {
                box.Items.Clear();
                box.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_NoChange"), Tag = "" });
                box.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_Thermal_Intelligent"), Tag = nameof(LenovoThermalMode.Intelligent) });
                box.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_Thermal_Battery"), Tag = nameof(LenovoThermalMode.BatterySaving) });
                box.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_Thermal_Performance"), Tag = nameof(LenovoThermalMode.ExtremePerformance) });
            }
        }
        finally
        {
            _syncingUi = false;
        }
    }

    private void PopulateMonitorChoices()
    {
        bool previousSync = _syncingUi;
        _syncingUi = true;
        try
        {
            PreferredMonitorCombo.Items.Clear();
            PreferredMonitorCombo.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_Widgets_DefaultMonitor"), Tag = "" });
            foreach (MonitorDescriptor monitor in MonitorHelper.EnumerateMonitors())
            {
                PreferredMonitorCombo.Items.Add(new ComboBoxItem
                {
                    Content = monitor.FriendlyName,
                    Tag = monitor.DeviceName
                });
            }
            SelectMonitorTag(_state.WidgetSettings.PreferredMonitorDevice);
        }
        finally
        {
            _syncingUi = previousSync;
        }
    }

    private void SelectMonitorTag(string deviceName)
    {
        string target = deviceName ?? "";
        ComboBoxItem? match = PreferredMonitorCombo.Items
            .Cast<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag?.ToString(), target, StringComparison.OrdinalIgnoreCase));
        PreferredMonitorCombo.SelectedItem = match ?? PreferredMonitorCombo.Items.Cast<ComboBoxItem>().FirstOrDefault();
    }

    private void EnsureRefreshRateChoices(int[] rates)
    {
        if (rates.Length == 0 || _populatedRates.SequenceEqual(rates)) return;
        _populatedRates = rates;

        foreach (var box in new[] { OverviewRefreshCombo, DisplayRefreshCombo })
        {
            box.Items.Clear();
            foreach (int hz in rates)
                box.Items.Add(new ComboBoxItem { Content = $"{hz} Hz", Tag = hz.ToString() });
        }

        foreach (var box in new[] { AcRefreshCombo, BatteryRefreshCombo })
        {
            string? previous = (box.SelectedItem as ComboBoxItem)?.Tag?.ToString();
            box.Items.Clear();
            box.Items.Add(new ComboBoxItem { Content = "변경 안 함", Tag = "0" });
            foreach (int hz in rates)
                box.Items.Add(new ComboBoxItem { Content = $"{hz} Hz", Tag = hz.ToString() });
            if (previous is not null) SelectTag(box, previous);
        }

        var settings = AutomationEngine.Settings;
        SelectTag(AcRefreshCombo, settings.Ac.RefreshRate?.ToString() ?? "0");
        SelectTag(BatteryRefreshCombo, settings.Battery.RefreshRate?.ToString() ?? "0");
    }

    private void LoadAutomationControls()
    {
        _syncingUi = true;
        try
        {
            var settings = AutomationEngine.Settings;
            AutomationEnabledToggle.IsChecked = settings.Ac.Enabled || settings.Battery.Enabled;
            SelectTag(AcRefreshCombo, settings.Ac.RefreshRate?.ToString() ?? "0");
            SelectTag(BatteryRefreshCombo, settings.Battery.RefreshRate?.ToString() ?? "0");
            SelectTag(AcPowerCombo, settings.Ac.PowerMode?.ToString() ?? "");
            SelectTag(BatteryPowerCombo, settings.Battery.PowerMode?.ToString() ?? "");
            SelectTag(AcBacklightCombo, settings.Ac.BacklightLevel?.ToString() ?? "-1");
            SelectTag(BatteryBacklightCombo, settings.Battery.BacklightLevel?.ToString() ?? "-1");
            SelectTag(AcThermalCombo, settings.Ac.ThermalMode?.ToString() ?? "");
            SelectTag(BatteryThermalCombo, settings.Battery.ThermalMode?.ToString() ?? "");
        }
        finally
        {
            _syncingUi = false;
        }
    }

    private void SyncInteractiveControls()
    {
        _syncingUi = true;
        try
        {
            EnsureRefreshRateChoices(_state.SupportedRefreshRates);
            OverviewConservationToggle.IsChecked = _state.ConservationEnabled;
            PowerConservationToggle.IsChecked = _state.ConservationEnabled;
            RapidChargeToggle.IsChecked = _state.RapidChargeEnabled;
            NightChargeCard.Visibility = _state.NightChargeSupported ? Visibility.Visible : Visibility.Collapsed;
            NightChargeToggle.IsChecked = _state.NightChargeEnabled;

            SelectTag(OverviewPowerCombo, _state.PowerMode.ToString());
            SelectTag(PowerModeCombo, _state.PowerMode.ToString());

            if (_state.RefreshRate > 0)
            {
                SelectTag(OverviewRefreshCombo, _state.RefreshRate.ToString());
                SelectTag(DisplayRefreshCombo, _state.RefreshRate.ToString());
            }

            if (_state.BrightnessSupported && Math.Abs(BrightnessSlider.Value - _state.Brightness) >= 1)
                BrightnessSlider.Value = _state.Brightness;

            SelectTag(BacklightCombo, _state.KeyboardBacklightLevel.ToString());
            BacklightAutoDimCard.Visibility = _state.BacklightAutoDimSupported ? Visibility.Visible : Visibility.Collapsed;
            BacklightAutoDimToggle.IsChecked = _state.BacklightAutoDimEnabled;
            BacklightReserveCard.Visibility = _state.BacklightReserveSupported ? Visibility.Visible : Visibility.Collapsed;
            BacklightReserveToggle.IsChecked = _state.BacklightReserveEnabled;

            bool showAlwaysOnUsbToggle = _state.AlwaysOnUsbControlEnabled;
            AlwaysOnUsbToggle.IsChecked = _state.AlwaysOnUsbEnabled;
            AlwaysOnUsbToggle.Visibility = showAlwaysOnUsbToggle ? Visibility.Visible : Visibility.Collapsed;
            AlwaysOnUsbReadOnlyPanel.Visibility = showAlwaysOnUsbToggle ? Visibility.Collapsed : Visibility.Visible;

            bool showFnLockToggle = _state.FnLockControlEnabled;
            FnLockToggle.IsChecked = _state.FnLockEnabled;
            FnLockToggle.Visibility = showFnLockToggle ? Visibility.Visible : Visibility.Collapsed;
            FnLockReadOnlyPanel.Visibility = showFnLockToggle ? Visibility.Collapsed : Visibility.Visible;

            int? thermalTag = _state.ThermalMode is null ? null : (int)_state.ThermalMode.Value;
            ThermalModeCombo.SelectedItem = ThermalModeCombo.Items
                .Cast<ComboBoxItem>()
                .FirstOrDefault(item => int.TryParse(item.Tag?.ToString(), out int tag) && tag == thermalTag);

            Visibility etaVisibility = string.IsNullOrWhiteSpace(_state.BatteryEtaText) ? Visibility.Collapsed : Visibility.Visible;
            OverviewBatteryEtaText.Visibility = etaVisibility;
            PowerBatteryEtaText.Visibility = etaVisibility;

            ErrorBanner.Visibility = string.IsNullOrWhiteSpace(_state.ErrorMessage) ? Visibility.Collapsed : Visibility.Visible;
        }
        finally
        {
            _syncingUi = false;
        }
    }

    private static void SelectTag(WpfComboBox box, string tag)
    {
        box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag?.ToString(), tag));
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = _state.RefreshAsync(force: true);

    private void Conservation_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || sender is not WpfCheckBox cb || cb.IsChecked is not bool enabled) return;
        _ = _state.SetConservationAsync(enabled);
    }

    private void RapidCharge_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || RapidChargeToggle.IsChecked is not bool enabled) return;
        _ = _state.SetRapidChargeAsync(enabled);
    }

    private void NightCharge_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || NightChargeToggle.IsChecked is not bool enabled) return;
        _ = _state.SetNightChargeAsync(enabled);
    }

    private void BacklightAutoDim_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || BacklightAutoDimToggle.IsChecked is not bool enabled) return;
        _ = _state.SetBacklightAutoDimAsync(enabled);
    }

    private void BacklightReserve_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || BacklightReserveToggle.IsChecked is not bool enabled) return;
        _ = _state.SetBacklightReserveAsync(enabled);
    }

    private void PowerMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || sender is not WpfComboBox { SelectedItem: ComboBoxItem item }) return;
        if (Enum.TryParse(item.Tag?.ToString(), out PowerMode mode))
            _ = _state.SetPowerModeAsync(mode);
    }

    private void RefreshRate_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || sender is not WpfComboBox { SelectedItem: ComboBoxItem item }) return;
        if (int.TryParse(item.Tag?.ToString(), out int hz) && hz > 0)
            _ = _state.SetRefreshRateAsync(hz);
    }

    private void Brightness_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingUi || !IsLoaded || !_state.BrightnessSupported) return;
        _state.SetBrightnessDebounced((int)Math.Round(e.NewValue));
    }

    private void Backlight_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || BacklightCombo.SelectedItem is not ComboBoxItem item) return;
        if (int.TryParse(item.Tag?.ToString(), out int level))
            _ = _state.SetBacklightLevelAsync(level);
    }

    private void FnLock_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || FnLockToggle.IsChecked is not bool enabled) return;
        _ = _state.SetFnLockAsync(enabled);
    }

    private void AlwaysOnUsb_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || AlwaysOnUsbToggle.IsChecked is not bool enabled) return;
        _ = _state.SetAlwaysOnUsbAsync(enabled);
    }

    private void ThermalMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || ThermalModeCombo.SelectedItem is not ComboBoxItem { Tag: string tag } || !int.TryParse(tag, out int value)) return;
        _ = _state.SetThermalModeAsync((LenovoThermalMode)value);
    }

    private AutomationProfile BuildProfile(bool enabled, WpfComboBox refresh, WpfComboBox power, WpfComboBox backlight, WpfComboBox thermal)
    {
        int? hz = int.TryParse((refresh.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int r) && r > 0 ? r : null;
        PowerMode? mode = Enum.TryParse((power.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out PowerMode p) ? p : null;
        int? level = int.TryParse((backlight.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int l) && l >= 0 ? l : null;
        LenovoThermalMode? thermalMode = Enum.TryParse((thermal.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out LenovoThermalMode t) ? t : null;
        return new AutomationProfile(enabled, hz, mode, level, thermalMode);
    }

    private void SaveAutomation_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            bool enabled = AutomationEnabledToggle.IsChecked == true;
            var settings = new AutomationSettings(
                BuildProfile(enabled, AcRefreshCombo, AcPowerCombo, AcBacklightCombo, AcThermalCombo),
                BuildProfile(enabled, BatteryRefreshCombo, BatteryPowerCombo, BatteryBacklightCombo, BatteryThermalCombo));
            AutomationEngine.Save(settings);
            _state.ErrorMessage = "";
            _state.StatusMessage = LocalizationManager.Get("Str_Power_AutomationSaved");
        }
        catch (Exception ex)
        {
            _state.ErrorMessage = ex.Message;
        }
    }

    // ==================== WIDGETS PAGE ====================

    private void UpdateWidgetSettings(Func<WidgetSettingsData, WidgetSettingsData> transform)
    {
        if (_syncingUi) return;
        try
        {
            WidgetSettingsData updated = transform(_state.WidgetSettings).Normalize();
            _state.SettingsStore.Save(updated);
            _state.ErrorMessage = "";
        }
        catch (Exception ex)
        {
            AppLogger.Default.Warning("MainWindow", "Failed to persist widget settings.", ex);
            _state.ErrorMessage = $"위젯 설정 저장 실패: {ex.Message}";
            SyncWidgetSettings();
        }
    }

    private void WidgetOverlayEnabled_Click(object sender, RoutedEventArgs e) =>
        UpdateWidgetSettings(s => s with { DesktopOverlayEnabled = WidgetOverlayEnabledToggle.IsChecked == true });

    private void WidgetTaskbarEnabled_Click(object sender, RoutedEventArgs e) =>
        UpdateWidgetSettings(s => s with { TaskbarMonitorEnabled = WidgetTaskbarEnabledToggle.IsChecked == true });

    private void WidgetTrayPercent_Click(object sender, RoutedEventArgs e) =>
        UpdateWidgetSettings(s => s with { TrayIconShowsBatteryPercent = WidgetTrayPercentToggle.IsChecked == true });

    private void OpenQuickPanel_Click(object sender, RoutedEventArgs e)
    {
        if (WpfApplication.Current is App app)
            app.ShowQuickPanel();
    }

    private void OpenWidgetsPage_Click(object sender, RoutedEventArgs e) => NavWidgets.IsChecked = true;

    private void WidgetLayout_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || OverlayLayoutCombo.SelectedItem is not ComboBoxItem item) return;
        if (Enum.TryParse(item.Tag?.ToString(), out OverlayLayout layout))
            UpdateWidgetSettings(s => s with { OverlayLayout = layout });
    }

    private void WidgetTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || WidgetThemeCombo.SelectedItem is not ComboBoxItem item) return;
        if (Enum.TryParse(item.Tag?.ToString(), out WidgetThemeMode mode))
            UpdateWidgetSettings(s => s with { ThemeMode = mode });
    }

    private void AppLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || AppLanguageCombo.SelectedItem is not ComboBoxItem item) return;
        if (Enum.TryParse(item.Tag?.ToString(), out AppLanguage language)
            && language != _state.WidgetSettings.Language)
        {
            UpdateWidgetSettings(s => s with { Language = language });
        }
    }

    private void OverlayScale_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingUi || !IsLoaded) return;
        double value = Math.Round(Math.Clamp(e.NewValue, 0.85, 1.35), 2);
        OverlayScaleValueText.Text = $"{Math.Round(value * 100):F0}%";
        if (Math.Abs(value - _state.WidgetSettings.OverlayScale) >= 0.005)
            UpdateWidgetSettings(s => s with { OverlayScale = value });
    }

    private void OverlayOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingUi || !IsLoaded) return;
        double value = Math.Round(Math.Clamp(e.NewValue, 0.0, 1.0), 2);
        OverlayOpacityValueText.Text = $"{Math.Round(value * 100):F0}%";
        if (Math.Abs(value - _state.WidgetSettings.OverlayOpacity) >= 0.005)
            UpdateWidgetSettings(s => s with { OverlayOpacity = value });
    }

    private void OverlayCornerRadius_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingUi || !IsLoaded) return;
        double value = Math.Clamp(Math.Round(e.NewValue), 0.0, 24.0);
        OverlayCornerRadiusValueText.Text = $"{value:F0} px";
        if (Math.Abs(value - _state.WidgetSettings.OverlayCornerRadius) >= 0.5)
            UpdateWidgetSettings(s => s with { OverlayCornerRadius = value });
    }

    private void OverlayCornerSnap_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || OverlayCornerSnapCombo.SelectedItem is not ComboBoxItem item) return;
        if (Enum.TryParse(item.Tag?.ToString(), out OverlayCornerSnap corner)
            && corner != _state.WidgetSettings.OverlayCornerSnap)
        {
            UpdateWidgetSettings(s => s with { OverlayCornerSnap = corner });
        }
    }

    private void PreferredMonitor_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || PreferredMonitorCombo.SelectedItem is not ComboBoxItem item) return;
        string device = item.Tag?.ToString() ?? "";
        if (!string.Equals(device, _state.WidgetSettings.PreferredMonitorDevice, StringComparison.OrdinalIgnoreCase))
            UpdateWidgetSettings(s => s with { PreferredMonitorDevice = device, OverlayLeft = null, OverlayTop = null });
    }

    private void ResetOverlayPosition_Click(object sender, RoutedEventArgs e)
    {
        UpdateWidgetSettings(s => s with { OverlayCornerSnap = OverlayCornerSnap.None, OverlayLeft = null, OverlayTop = null });
        _state.StatusMessage = LocalizationManager.Get("Str_Widgets_ResetPositionDone");
    }

    private void OverlayTopmost_Click(object sender, RoutedEventArgs e) =>
        UpdateWidgetSettings(s => s with { OverlayTopmost = OverlayTopmostToggle.IsChecked == true });

    private void OverlayLockPosition_Click(object sender, RoutedEventArgs e) =>
        UpdateWidgetSettings(s => s with { OverlayLockPosition = OverlayLockPositionToggle.IsChecked == true });

    private void OverlaySnapToEdges_Click(object sender, RoutedEventArgs e) =>
        UpdateWidgetSettings(s => s with { OverlaySnapToEdges = OverlaySnapToEdgesToggle.IsChecked == true });

    private void OverlayAutoHideFullscreen_Click(object sender, RoutedEventArgs e) =>
        UpdateWidgetSettings(s => s with { OverlayAutoHideFullscreen = OverlayAutoHideFullscreenToggle.IsChecked == true });

    private void OverlayClickThrough_Click(object sender, RoutedEventArgs e) =>
        UpdateWidgetSettings(s => s with { OverlayClickThrough = OverlayClickThroughToggle.IsChecked == true });

    private void QuickPanelPinned_Click(object sender, RoutedEventArgs e) =>
        UpdateWidgetSettings(s => s with { QuickPanelPinned = QuickPanelPinnedToggle.IsChecked == true });

    private void RefreshPolicy_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || RefreshPolicyCombo.SelectedItem is not ComboBoxItem item) return;
        if (Enum.TryParse(item.Tag?.ToString(), out WidgetRefreshPolicy policy))
            UpdateWidgetSettings(s => s with { RefreshPolicy = policy });
    }

    private void ResetWidgetSettings_Click(object sender, RoutedEventArgs e)
    {
        if (WpfMessageBox.Show(
                this,
                LocalizationManager.Get("Str_Widgets_ResetConfirmBody"),
                LocalizationManager.Get("Str_Widgets_ResetConfirmTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            _state.SettingsStore.ResetToDefaults();
            WidgetMetricsHintText.Visibility = Visibility.Collapsed;
            _state.ErrorMessage = "";
            _state.StatusMessage = LocalizationManager.Get("Str_Widgets_ResetAllDone");
        }
        catch (Exception ex)
        {
            AppLogger.Default.Warning("MainWindow", "Failed to reset widget settings.", ex);
            _state.ErrorMessage = $"위젯 설정 초기화 실패: {ex.Message}";
        }
    }

    private void SyncMetricList(
        ObservableCollection<WidgetMetricListItem> target,
        WpfListBox listBox,
        IReadOnlyList<WidgetMetricKind> enabledOrder)
    {
        List<WidgetMetricKind> effectiveEnabled = enabledOrder.Count > 0
            ? enabledOrder.Distinct().ToList()
            : [WidgetMetricKind.BatteryPercent];

        var canonicalMetrics = GetCanonicalWidgetMetrics();
        if (target.Count == canonicalMetrics.Length)
        {
            List<WidgetMetricKind> currentEnabled = target.Where(i => i.IsSelected).Select(i => i.Kind).ToList();
            if (currentEnabled.SequenceEqual(effectiveEnabled))
                return;
        }

        WidgetMetricKind? selectedKind = (listBox.SelectedItem as WidgetMetricListItem)?.Kind;
        target.Clear();

        var added = new HashSet<WidgetMetricKind>();
        foreach (WidgetMetricKind kind in effectiveEnabled)
        {
            var match = canonicalMetrics.FirstOrDefault(m => m.Kind == kind);
            if (!string.IsNullOrEmpty(match.Label) && added.Add(kind))
                target.Add(new WidgetMetricListItem(kind, match.Label, isSelected: true));
        }

        foreach (var (kind, label) in canonicalMetrics)
        {
            if (added.Add(kind))
                target.Add(new WidgetMetricListItem(kind, label, isSelected: false));
        }

        if (selectedKind is WidgetMetricKind sk)
            listBox.SelectedItem = target.FirstOrDefault(i => i.Kind == sk);
        else if (target.Count > 0 && listBox.SelectedIndex < 0)
            listBox.SelectedIndex = 0;
    }

    private void OverlayMetricsList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateMetricReorderButtons();
    private void TaskbarMetricsList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateMetricReorderButtons();

    private void UpdateMetricReorderButtons()
    {
        int oi = OverlayMetricsList.SelectedIndex;
        OverlayMetricUpButton.IsEnabled = oi > 0;
        OverlayMetricDownButton.IsEnabled = oi >= 0 && oi < _overlayMetricItems.Count - 1;

        int ti = TaskbarMetricsList.SelectedIndex;
        TaskbarMetricUpButton.IsEnabled = ti > 0;
        TaskbarMetricDownButton.IsEnabled = ti >= 0 && ti < _taskbarMetricItems.Count - 1;
    }

    private void OverlayMetricCheck_Click(object sender, RoutedEventArgs e) =>
        HandleMetricCheckClick(sender, _overlayMetricItems, OverlayMetricsList, isOverlay: true);

    private void TaskbarMetricCheck_Click(object sender, RoutedEventArgs e) =>
        HandleMetricCheckClick(sender, _taskbarMetricItems, TaskbarMetricsList, isOverlay: false);

    private void HandleMetricCheckClick(
        object sender,
        ObservableCollection<WidgetMetricListItem> items,
        WpfListBox listBox,
        bool isOverlay)
    {
        if (_syncingUi || sender is not WpfCheckBox { DataContext: WidgetMetricListItem item } cb)
            return;

        listBox.SelectedItem = item;
        bool wantSelected = cb.IsChecked == true;
        if (!wantSelected && items.Count(i => i.IsSelected && !ReferenceEquals(i, item)) == 0)
        {
            cb.IsChecked = true;
            item.IsSelected = true;
            WidgetMetricsHintText.Text = LocalizationManager.Get("Str_Widgets_MinOneMetric");
            WidgetMetricsHintText.Visibility = Visibility.Visible;
            return;
        }

        WidgetMetricsHintText.Visibility = Visibility.Collapsed;
        item.IsSelected = wantSelected;
        CommitMetricList(items, isOverlay);
    }

    private void OverlayMetricUp_Click(object sender, RoutedEventArgs e) =>
        MoveSelectedMetric(_overlayMetricItems, OverlayMetricsList, -1, isOverlay: true);

    private void OverlayMetricDown_Click(object sender, RoutedEventArgs e) =>
        MoveSelectedMetric(_overlayMetricItems, OverlayMetricsList, +1, isOverlay: true);

    private void TaskbarMetricUp_Click(object sender, RoutedEventArgs e) =>
        MoveSelectedMetric(_taskbarMetricItems, TaskbarMetricsList, -1, isOverlay: false);

    private void TaskbarMetricDown_Click(object sender, RoutedEventArgs e) =>
        MoveSelectedMetric(_taskbarMetricItems, TaskbarMetricsList, +1, isOverlay: false);

    private void MoveSelectedMetric(
        ObservableCollection<WidgetMetricListItem> items,
        WpfListBox listBox,
        int delta,
        bool isOverlay)
    {
        int index = listBox.SelectedIndex;
        int targetIndex = index + delta;
        if (index < 0 || targetIndex < 0 || targetIndex >= items.Count)
            return;

        items.Move(index, targetIndex);
        listBox.SelectedIndex = targetIndex;
        UpdateMetricReorderButtons();
        CommitMetricList(items, isOverlay);
    }

    private void CommitMetricList(ObservableCollection<WidgetMetricListItem> items, bool isOverlay)
    {
        List<WidgetMetricKind> enabled = items.Where(i => i.IsSelected).Select(i => i.Kind).ToList();
        if (enabled.Count == 0)
            enabled.Add(WidgetMetricKind.BatteryPercent);

        UpdateWidgetSettings(s => isOverlay ? s with { OverlayMetrics = enabled } : s with { TaskbarMetrics = enabled });
    }

    private void UpdateWidgetPreview()
    {
        if (!IsInitialized) return;

        WidgetSettingsData settings = _state.WidgetSettings.Normalize();
        WindowChrome.ApplyWidgetThemeResources(OverlayPreviewRoot, settings.ThemeMode, settings.OverlayOpacity, transparentTaskbar: false);

        OverlayPreviewScaleTransform.ScaleX = settings.OverlayScale;
        OverlayPreviewScaleTransform.ScaleY = settings.OverlayScale;

        string layoutLabel = settings.OverlayLayout switch
        {
            OverlayLayout.Vertical => LocalizationManager.Get("Str_Widgets_LayoutShortV"),
            OverlayLayout.Compact => LocalizationManager.Get("Str_Widgets_LayoutShortC"),
            _ => LocalizationManager.Get("Str_Widgets_LayoutShortH")
        };
        string themeLabel = settings.ThemeMode switch
        {
            WidgetThemeMode.Light => LocalizationManager.Get("Str_Widgets_ThemeLight"),
            WidgetThemeMode.Dark => LocalizationManager.Get("Str_Widgets_ThemeDark"),
            _ => LocalizationManager.Get("Str_Widgets_ThemeSystem")
        };
        WidgetPreviewMetaText.Text = LocalizationManager.Format(
            "Str_Widgets_PreviewMeta",
            layoutLabel,
            themeLabel,
            Math.Round(settings.OverlayScale * 100),
            Math.Round(settings.OverlayOpacity * 100),
            settings.OverlayCornerRadius);

        List<WidgetMetricKind> overlayMetrics = settings.OverlayMetrics.Count > 0
            ? settings.OverlayMetrics
            : [WidgetMetricKind.BatteryPercent];

        OverlayPreviewRoot.CornerRadius = new CornerRadius(settings.OverlayCornerRadius);

        switch (settings.OverlayLayout)
        {
            case OverlayLayout.Vertical:
                OverlayPreviewRoot.Padding = new Thickness(11, 8, 11, 8);
                OverlayPreviewRoot.MinHeight = 0;
                PreviewHorizontalPanel.Visibility = Visibility.Collapsed;
                PreviewVerticalPanel.Visibility = Visibility.Visible;
                PreviewCompactPanel.Visibility = Visibility.Collapsed;
                BuildPreviewVertical(overlayMetrics);
                break;

            case OverlayLayout.Compact:
                OverlayPreviewRoot.Padding = new Thickness(10, 4, 10, 4);
                OverlayPreviewRoot.MinHeight = 28;
                PreviewHorizontalPanel.Visibility = Visibility.Collapsed;
                PreviewVerticalPanel.Visibility = Visibility.Collapsed;
                PreviewCompactPanel.Visibility = Visibility.Visible;
                BuildPreviewCompact();
                break;

            default:
                OverlayPreviewRoot.Padding = new Thickness(11, 5, 11, 5);
                OverlayPreviewRoot.MinHeight = 30;
                PreviewHorizontalPanel.Visibility = Visibility.Visible;
                PreviewVerticalPanel.Visibility = Visibility.Collapsed;
                PreviewCompactPanel.Visibility = Visibility.Collapsed;
                BuildPreviewHorizontal(PreviewHorizontalPanel, overlayMetrics, OverlayPreviewRoot);
                break;
        }

        // Taskbar Monitor compact preview strip
        bool darkTaskbar = WindowChrome.ResolveDarkMode(settings.ThemeMode, forTaskbar: true);
        TaskbarPreviewBar.Background = darkTaskbar ? DarkTaskbarPreviewBg : LightTaskbarPreviewBg;
        TaskbarPreviewTrayLabel.Foreground = darkTaskbar ? DarkTaskbarPreviewLabel : LightTaskbarPreviewLabel;
        TaskbarPreviewDivider.Background = darkTaskbar ? DarkTaskbarPreviewDivider : LightTaskbarPreviewDivider;

        if (WpfApplication.Current is App app)
            TaskbarMonitorStatusText.Text = app.GetTaskbarMonitorStatus();

        WindowChrome.ApplyWidgetThemeResources(TaskbarPreviewRoot, settings.ThemeMode, 1.0, transparentTaskbar: true);
        List<WidgetMetricKind> taskbarMetrics = settings.TaskbarMetrics.Count > 0
            ? settings.TaskbarMetrics
            : [WidgetMetricKind.BatteryPercent];
        BuildPreviewHorizontal(TaskbarPreviewPanel, taskbarMetrics, TaskbarPreviewRoot);
    }

    private void BuildPreviewCompact()
    {
        PreviewCompactPanel.Children.Clear();
        MediaBrush? dotBrush = ResolvePreviewStatusDotBrush(OverlayPreviewRoot);
        if (dotBrush is not null)
        {
            PreviewCompactPanel.Children.Add(new WpfEllipse
            {
                Width = 6,
                Height = 6,
                Fill = dotBrush,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        PreviewCompactPanel.Children.Add(CreatePreviewMetricText(_state.BatteryPercentText, 12.5, FontWeights.SemiBold, "PrimaryTextBrush"));
        PreviewCompactPanel.Children.Add(CreatePreviewDivider());
        PreviewCompactPanel.Children.Add(CreatePreviewMetricText(_state.BatteryPowerCompactText, 12, FontWeights.Normal, _state.Charging ? "ChargingBrush" : "SecondaryTextBrush"));
    }

    private void BuildPreviewHorizontal(StackPanel panel, IReadOnlyList<WidgetMetricKind> metrics, FrameworkElement resourceRoot)
    {
        panel.Children.Clear();
        bool hasItem = false;
        foreach (WidgetMetricKind kind in metrics)
        {
            UIElement item = BuildPreviewHorizontalMetric(kind, resourceRoot);
            if (hasItem)
                panel.Children.Add(CreatePreviewDivider());
            panel.Children.Add(item);
            hasItem = true;
        }
    }

    private UIElement BuildPreviewHorizontalMetric(WidgetMetricKind kind, FrameworkElement resourceRoot) => kind switch
    {
        WidgetMetricKind.BatteryPercent => BuildPreviewBatteryInline(resourceRoot),
        WidgetMetricKind.BatteryPower => CreatePreviewMetricText(_state.BatteryPowerCompactText, 12, FontWeights.Normal, _state.Charging ? "ChargingBrush" : "SecondaryTextBrush"),
        WidgetMetricKind.BatteryEta => CreatePreviewMetricText(string.IsNullOrWhiteSpace(_state.BatteryEtaText) ? "--" : _state.BatteryEtaText, 11.5, FontWeights.Normal, "SecondaryTextBrush"),
        WidgetMetricKind.CpuUsage => CreatePreviewLabeledInline("CPU", _state.CpuText),
        WidgetMetricKind.RamUsage => CreatePreviewLabeledInline("RAM", FormatRamPercentText()),
        WidgetMetricKind.RefreshRate => CreatePreviewMetricText(_state.RefreshRate > 0 ? $"{_state.RefreshRate}Hz" : "--", 12, FontWeights.Normal, "SecondaryTextBrush"),
        WidgetMetricKind.ThermalMode => CreatePreviewMetricText(_state.ThermalModeSupported ? FormatThermalShort(_state.ThermalMode) : LocalizationManager.Get("Str_Unsupported"), 11.5, FontWeights.Normal, "SecondaryTextBrush"),
        _ => CreatePreviewMetricText("--", 12, FontWeights.Normal, "SecondaryTextBrush")
    };

    private StackPanel BuildPreviewBatteryInline(FrameworkElement resourceRoot)
    {
        var panel = new StackPanel { Orientation = WpfOrientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        MediaBrush? dotBrush = ResolvePreviewStatusDotBrush(resourceRoot);
        if (dotBrush is not null)
        {
            panel.Children.Add(new WpfEllipse
            {
                Width = 6,
                Height = 6,
                Fill = dotBrush,
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        panel.Children.Add(CreatePreviewMetricText(_state.BatteryPercentText, 12.5, FontWeights.SemiBold, "PrimaryTextBrush"));
        return panel;
    }

    private void BuildPreviewVertical(IReadOnlyList<WidgetMetricKind> metrics)
    {
        PreviewVerticalPanel.Children.Clear();
        bool first = true;
        foreach (WidgetMetricKind kind in metrics)
        {
            string label;
            string value;
            double? percent = null;
            string? barBrushKey = null;

            switch (kind)
            {
                case WidgetMetricKind.BatteryPercent:
                    label = LocalizationManager.Get("Str_Battery");
                    value = _state.BatteryPercentText;
                    percent = _state.HasLoadedOnce ? Math.Clamp(_state.BatteryPercent, 0, 100) : 0;
                    barBrushKey = _state.Charging ? "ChargingBrush" : (_state.ConservationEnabled ? "ConservationBrush" : "AccentBrush");
                    break;

                case WidgetMetricKind.BatteryPower:
                    label = LocalizationManager.Get(_state.Charging ? "Str_Battery_ChargePower" : "Str_Battery_DischargePower");
                    value = _state.BatteryPowerCompactText;
                    break;

                case WidgetMetricKind.BatteryEta:
                    label = LocalizationManager.Get("Str_Battery_EstimatedTime");
                    value = string.IsNullOrWhiteSpace(_state.BatteryEtaText) ? "--" : _state.BatteryEtaText;
                    break;

                case WidgetMetricKind.CpuUsage:
                    label = "CPU";
                    value = _state.CpuText;
                    percent = _state.HasLoadedOnce ? Math.Clamp(_state.CpuPercent, 0, 100) : 0;
                    barBrushKey = "AccentBrush";
                    break;

                case WidgetMetricKind.RamUsage:
                    label = "RAM";
                    value = _state.HasLoadedOnce && _state.RamTotalGB > 0
                        ? $"{_state.RamUsedGB:F1} / {_state.RamTotalGB:F0} GB"
                        : "--";
                    percent = _state.HasLoadedOnce && _state.RamTotalGB > 0
                        ? Math.Clamp(_state.RamUsedGB * 100.0 / _state.RamTotalGB, 0, 100)
                        : 0;
                    barBrushKey = "AccentBrush";
                    break;

                case WidgetMetricKind.RefreshRate:
                    label = LocalizationManager.Get("Str_QuickPanel_RefreshRate");
                    value = _state.RefreshRateText;
                    break;

                case WidgetMetricKind.ThermalMode:
                    label = LocalizationManager.Get("Str_Metric_ThermalMode");
                    value = _state.ThermalModeSupported ? FormatThermalShort(_state.ThermalMode) : LocalizationManager.Get("Str_Unsupported");
                    break;

                default:
                    continue;
            }

            var container = new StackPanel
            {
                Margin = first ? new Thickness(0) : new Thickness(0, 6, 0, 0)
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var labelText = CreatePreviewMetricText(label, 11.5, FontWeights.Normal, "SecondaryTextBrush");
            Grid.SetColumn(labelText, 0);
            row.Children.Add(labelText);

            var valueText = CreatePreviewMetricText(value, 12, FontWeights.SemiBold, "PrimaryTextBrush");
            valueText.Margin = new Thickness(14, 0, 0, 0);
            Grid.SetColumn(valueText, 1);
            row.Children.Add(valueText);

            container.Children.Add(row);

            if (percent is double p)
            {
                var bar = new WpfProgressBar
                {
                    Minimum = 0,
                    Maximum = 100,
                    Value = p,
                    Height = 3,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                if (TryFindResource("CompactProgressBar") is Style barStyle)
                    bar.Style = barStyle;
                if (barBrushKey is not null)
                    bar.SetResourceReference(WpfControl.ForegroundProperty, barBrushKey);
                container.Children.Add(bar);
            }

            PreviewVerticalPanel.Children.Add(container);
            first = false;
        }
    }

    private StackPanel CreatePreviewLabeledInline(string label, string value)
    {
        var panel = new StackPanel { Orientation = WpfOrientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var lbl = CreatePreviewMetricText(label, 11, FontWeights.Normal, "TertiaryTextBrush");
        lbl.Margin = new Thickness(0, 0, 4, 0);
        panel.Children.Add(lbl);
        panel.Children.Add(CreatePreviewMetricText(value, 12, FontWeights.Medium, "PrimaryTextBrush"));
        return panel;
    }

    private static Border CreatePreviewDivider()
    {
        var divider = new Border
        {
            Width = 1,
            Height = 11,
            Margin = new Thickness(8, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        divider.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
        return divider;
    }

    private TextBlock CreatePreviewMetricText(string text, double fontSize, FontWeight weight, string brushKey)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = weight,
            VerticalAlignment = VerticalAlignment.Center
        };
        Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
        if (TryFindResource("AppFont") is MediaFontFamily font)
            tb.FontFamily = font;
        tb.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        return tb;
    }

    private MediaBrush? ResolvePreviewStatusDotBrush(FrameworkElement root)
    {
        if (_state.IsDataStale && _state.HasLoadedOnce)
            return root.TryFindResource("StaleIndicatorBrush") as MediaBrush;
        if (_state.Charging)
            return root.TryFindResource("ChargingBrush") as MediaBrush;
        if (_state.ConservationEnabled)
            return root.TryFindResource("ConservationBrush") as MediaBrush;
        return null;
    }

    private string FormatRamPercentText()
    {
        if (!_state.HasLoadedOnce || _state.RamTotalGB <= 0)
            return "--";
        double pct = Math.Clamp(_state.RamUsedGB * 100.0 / _state.RamTotalGB, 0, 100);
        return $"{pct:F0}%";
    }

    private static string FormatThermalShort(LenovoThermalMode? mode) => mode switch
    {
        LenovoThermalMode.Intelligent => LocalizationManager.Get("Str_Thermal_Short_Intelligent"),
        LenovoThermalMode.BatterySaving => LocalizationManager.Get("Str_Thermal_Short_Battery"),
        LenovoThermalMode.ExtremePerformance => LocalizationManager.Get("Str_Thermal_Short_Performance"),
        _ => "--"
    };

    // ==================== VANTAGE SERVICE & SETTINGS ====================

    private async void DisableVantageService_Click(object sender, RoutedEventArgs e) => await ControlVantageServiceAsync(disable: true);
    private async void EnableVantageService_Click(object sender, RoutedEventArgs e) => await ControlVantageServiceAsync(disable: false);

    private async Task ControlVantageServiceAsync(bool disable)
    {
        string action = disable ? "stop and disable" : "enable and start";
        if (WpfMessageBox.Show(this, $"This will {action} LenovoVantageService using an elevated command. Continue?", "Lenovo Vantage service", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        try
        {
            int exitCode = await Task.Run(() => VantageServiceControl.RunElevatedControl(disable));
            if (exitCode == 1223)
                _state.StatusMessage = "UAC request was canceled.";
            else if (exitCode != 0)
                _state.ErrorMessage = $"Lenovo Vantage service command failed with exit code {exitCode}.";
            else
                _state.StatusMessage = "Lenovo Vantage service command completed.";
            await _state.RefreshAsync(force: true);
        }
        catch (Exception ex) { _state.ErrorMessage = ex.Message; }
    }

    private void Startup_Click(object sender, RoutedEventArgs e)
    {
        try { StartupSettings.StartWithWindows = StartupToggle.IsChecked == true; }
        catch (Exception ex) { _state.ErrorMessage = ex.Message; }
    }

    private void Minimized_Click(object sender, RoutedEventArgs e)
    {
        try { StartupSettings.StartMinimized = MinimizedToggle.IsChecked == true; }
        catch (Exception ex) { _state.ErrorMessage = ex.Message; }
    }

    private void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "진단 보고서 내보내기",
            Filter = "텍스트 파일 (*.txt)|*.txt|모든 파일 (*.*)|*.*",
            FileName = "OpenVantage-diagnostics.txt",
            DefaultExt = ".txt",
            AddExtension = true
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            string summary = BuildDiagnosticsSummary();
            AppLogger.Default.ExportDiagnostics(dialog.FileName, summary);
            AppLogger.Default.Info("Diagnostics", "Exported sanitized diagnostics report.");
            DiagnosticsExportStatusText.Text = $"진단 보고서를 저장했습니다: {Path.GetFileName(dialog.FileName)}";
            DiagnosticsExportStatusText.Visibility = Visibility.Visible;
            _state.StatusMessage = "진단 보고서를 내보냈습니다.";
        }
        catch (Exception ex)
        {
            AppLogger.Default.Warning("Diagnostics", "Failed to export diagnostics report.", ex);
            DiagnosticsExportStatusText.Text = $"내보내기 실패: {ex.Message}";
            DiagnosticsExportStatusText.Visibility = Visibility.Visible;
            _state.ErrorMessage = $"진단 보고서 내보내기 실패: {ex.Message}";
        }
    }

    private string BuildDiagnosticsSummary()
    {
        WidgetSettingsData ws = _state.WidgetSettings.Normalize();
        string taskbarStatus = WpfApplication.Current is App app ? app.GetTaskbarMonitorStatus() : "unknown";

        var sb = new StringBuilder();
        sb.AppendLine($"Device: {_state.MachineSummaryText}");
        sb.AppendLine($"BIOS: {_state.BiosSummaryText}");
        sb.AppendLine($"LastUpdated: {_state.LastUpdatedText} (Stale={_state.IsDataStale})");
        sb.AppendLine($"EventMonitor: {_state.EventMonitorStatusText}");
        sb.AppendLine($"Battery: {_state.BatteryPercentText} | {_state.BatteryStateText} | Cycles={_state.BatteryCyclesText} | Capacity={_state.BatteryCapacityText}");
        sb.AppendLine($"BatteryStatic: {_state.BatteryManufacturerSummaryText}");
        sb.AppendLine($"BatteryMetadata: AdapterPower={_state.AdapterPowerText} | BatteryTemp={_state.BatteryTemperatureText}");
        sb.AppendLine($"Power: WindowsMode={_state.PowerMode} | Conservation={_state.ConservationEnabled} | RapidCharge={_state.RapidChargeEnabled} | Thermal={_state.ThermalModeStatusText}");
        sb.AppendLine($"Display: {_state.ResolutionText} @ {_state.RefreshRateText} | Brightness={_state.BrightnessText}");
        sb.AppendLine($"Widgets: Overlay={ws.DesktopOverlayEnabled} ({ws.OverlayLayout}, Scale={ws.OverlayScale:F2}, Opacity={ws.OverlayOpacity:F2}, Radius={ws.OverlayCornerRadius:F0}, CornerSnap={ws.OverlayCornerSnap}, Theme={ws.ThemeMode}, ClickThrough={ws.OverlayClickThrough})");
        sb.AppendLine($"TaskbarMonitor: Enabled={ws.TaskbarMonitorEnabled} | Status={taskbarStatus}");
        sb.AppendLine($"RefreshPolicy: {ws.RefreshPolicy} | TrayBatteryPercent={ws.TrayIconShowsBatteryPercent} | QuickPanelPinned={ws.QuickPanelPinned}");
        sb.AppendLine($"HardwareDiagnostics: {_state.HardwareDiagnosticsText}");
        sb.AppendLine($"LenovoService: {_state.LenovoServiceStatus}");
        sb.AppendLine("Capabilities:");
        foreach (FeatureCapability cap in _state.Capabilities.Snapshot().Values.OrderBy(c => c.Id, StringComparer.OrdinalIgnoreCase))
            sb.AppendLine($"  - {cap.Id}: {cap.State} ({cap.Backend}) — {cap.Detail}");
        return sb.ToString().TrimEnd();
    }

    private void SystemUpdate_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(AppState.LenovoSystemUpdatePath) { UseShellExecute = true }); }
        catch (Exception ex) { _state.ErrorMessage = ex.Message; }
    }

    // ==================== UPDATES PAGE ====================

    public static IReadOnlyList<LenovoUpdateItem> FilterAndSortUpdates(
        IEnumerable<LenovoUpdateItem> items,
        bool onlyUpdatesNeeded,
        string statusFilter,
        string sortMode,
        string searchQuery)
    {
        ArgumentNullException.ThrowIfNull(items);

        string normalizedStatus = (statusFilter ?? "").Trim();
        string normalizedSort = (sortMode ?? "").Trim();
        string normalizedQuery = (searchQuery ?? "").Trim();

        IEnumerable<LenovoUpdateItem> query = items;

        if (onlyUpdatesNeeded)
            query = query.Where(IsUpdateAvailable);

        query = normalizedStatus.ToLowerInvariant() switch
        {
            "" or "all" or "전체" => query,
            "available" or "업데이트 필요" or "업데이트 가능" => query.Where(IsUpdateAvailable),
            "uptodate" or "up-to-date" or "최신" => query.Where(IsUpdateUpToDate),
            "notcomparable" or "not-comparable" or "비교 불가" or "버전 비교 불가" => query.Where(IsUpdateNotComparable),
            "error" or "오류" => query.Where(IsUpdateError),
            _ => query
        };

        if (normalizedQuery.Length > 0)
        {
            query = query.Where(item =>
                item.Title.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase)
                || item.Category.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase)
                || item.Version.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase)
                || item.ReleaseDate.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase)
                || item.Comparison.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase)
                || item.Detail.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase));
        }

        query = normalizedSort.ToLowerInvariant() switch
        {
            "name" or "이름순" => query
                .OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(i => i.Version, StringComparer.OrdinalIgnoreCase),
            "status" or "상태순" => query
                .OrderBy(GetUpdateStatusRank)
                .ThenBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase),
            "releasedate" or "release-date" or "배포일순" => query
                .OrderByDescending(ParseReleaseDateSortKey)
                .ThenByDescending(i => i.ReleaseDate, StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase),
            _ => query
        };

        return query.ToArray();
    }

    private static bool IsUpdateAvailable(LenovoUpdateItem item) =>
        item.Comparison.Contains("업데이트", StringComparison.OrdinalIgnoreCase)
        || item.Comparison.Equals("Available", StringComparison.OrdinalIgnoreCase);

    private static bool IsUpdateUpToDate(LenovoUpdateItem item) =>
        item.Comparison.Contains("최신", StringComparison.OrdinalIgnoreCase)
        || item.Comparison.Equals("UpToDate", StringComparison.OrdinalIgnoreCase);

    private static bool IsUpdateError(LenovoUpdateItem item) =>
        item.Comparison.Contains("오류", StringComparison.OrdinalIgnoreCase)
        || item.Comparison.Contains("실패", StringComparison.OrdinalIgnoreCase)
        || item.Comparison.Equals("Error", StringComparison.OrdinalIgnoreCase)
        || item.Detail.Contains("메타데이터 확인 실패", StringComparison.OrdinalIgnoreCase)
        || item.Detail.Contains("다운로드 실패", StringComparison.OrdinalIgnoreCase)
        || item.Detail.Contains("실패:", StringComparison.OrdinalIgnoreCase)
        || item.Detail.Contains("error", StringComparison.OrdinalIgnoreCase);

    private static bool IsUpdateNotComparable(LenovoUpdateItem item) =>
        !IsUpdateAvailable(item) && !IsUpdateUpToDate(item) && !IsUpdateError(item);

    private static int GetUpdateStatusRank(LenovoUpdateItem item)
    {
        if (IsUpdateAvailable(item)) return 0;
        if (IsUpdateError(item)) return 1;
        if (IsUpdateNotComparable(item)) return 2;
        return 3;
    }

    private static DateTime ParseReleaseDateSortKey(LenovoUpdateItem item)
    {
        if (string.IsNullOrWhiteSpace(item.ReleaseDate))
            return DateTime.MinValue;
        return DateTime.TryParse(item.ReleaseDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed)
            ? parsed
            : DateTime.MinValue;
    }

    private void UpdatesFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        ApplyUpdatesFilter();
    }

    private void UpdatesSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        ApplyUpdatesFilter();
    }

    private void ApplyUpdatesFilter()
    {
        bool onlyAvailable = UpdatesOnlyAvailableToggle.IsChecked == true;
        string statusFilter = (UpdatesStatusFilterCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        string sortMode = (UpdatesSortCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Default";
        string searchQuery = UpdatesSearchBox.Text ?? "";

        IReadOnlyList<LenovoUpdateItem> filtered = FilterAndSortUpdates(
            _allUpdateItems,
            onlyAvailable,
            statusFilter,
            sortMode,
            searchQuery);

        _updateItems.Clear();
        foreach (LenovoUpdateItem item in filtered)
            _updateItems.Add(item);

        UpdateUpdatesFilterSummary();
    }

    private void UpdateUpdatesFilterSummary()
    {
        int total = _allUpdateItems.Count;
        int shown = _updateItems.Count;
        int available = _allUpdateItems.Count(IsUpdateAvailable);

        if (!_hasCheckedUpdates && total == 0)
        {
            UpdatesFilterSummaryText.Text = "";
            UpdatesEmptyBanner.Visibility = Visibility.Collapsed;
            return;
        }

        UpdatesFilterSummaryText.Text = $"표시 {shown} / 전체 {total}개 · 업데이트 필요 {available}개";
        UpdatesEmptyBanner.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdatesEmptyText.Text = total == 0
            ? "확인된 업데이트 패키지가 없습니다."
            : "조건에 맞는 업데이트 항목이 없습니다.";
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_updatesCts is not null) return;
        _updatesCts = new CancellationTokenSource();
        CheckUpdatesButton.IsEnabled = false;
        CancelUpdatesButton.IsEnabled = true;
        UpdatesErrorBanner.Visibility = Visibility.Collapsed;
        UpdatesEmptyBanner.Visibility = Visibility.Collapsed;
        UpdatesStatus.Text = "업데이트 카탈로그를 확인하는 중...";
        try
        {
            await _state.RefreshAsync(force: false);
            if (string.IsNullOrWhiteSpace(_state.Model))
                throw new InvalidOperationException("Machine model is not available yet. Refresh the device state and retry.");

            var progress = new Progress<string>(message => UpdatesStatus.Text = message);
            IReadOnlyList<LenovoUpdateItem> found = await LenovoUpdates.CheckAsync(_state.Model, progress, _updatesCts.Token);
            _allUpdateItems.Clear();
            _allUpdateItems.AddRange(found);
            _hasCheckedUpdates = true;
            ApplyUpdatesFilter();

            DateTime now = DateTime.Now;
            UpdatesLastCheckedText.Text = $"마지막 확인: {now:yyyy-MM-dd HH:mm:ss}";
            UpdatesStatus.Text = $"{found.Count}개 패키지를 확인했습니다.";
        }
        catch (OperationCanceledException)
        {
            UpdatesStatus.Text = "업데이트 확인을 취소했습니다.";
        }
        catch (Exception ex)
        {
            AppLogger.Default.Warning("Updates", "Catalog check failed.", ex);
            UpdatesErrorText.Text = $"업데이트 확인 실패: {ex.Message}";
            UpdatesErrorBanner.Visibility = Visibility.Visible;
            UpdatesStatus.Text = "업데이트 카탈로그 확인 중 오류가 발생했습니다.";
        }
        finally
        {
            _updatesCts.Dispose();
            _updatesCts = null;
            CheckUpdatesButton.IsEnabled = true;
            CancelUpdatesButton.IsEnabled = _downloadCts is not null;
        }
    }

    private void CancelUpdates_Click(object sender, RoutedEventArgs e)
    {
        _updatesCts?.Cancel();
        _downloadCts?.Cancel();
    }

    private async void UpdateDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton { DataContext: LenovoUpdateItem item } || item.IsBusy || _downloadCts is not null) return;
        _downloadCts = new CancellationTokenSource();
        item.IsBusy = true;
        item.Progress = 0;
        CancelUpdatesButton.IsEnabled = true;
        try
        {
            var progress = new Progress<double>(value => item.Progress = value);
            item.LocalPath = await LenovoUpdates.DownloadAsync(item, progress, _downloadCts.Token);
            item.Detail = $"SHA-256 확인 완료 · {item.LocalPath}";
        }
        catch (OperationCanceledException) { item.Detail = "다운로드를 취소했습니다."; }
        catch (Exception ex) { item.Detail = $"다운로드 실패: {ex.Message}"; }
        finally
        {
            item.IsBusy = false;
            _downloadCts?.Dispose();
            _downloadCts = null;
            CancelUpdatesButton.IsEnabled = _updatesCts is not null;
            ApplyUpdatesFilter();
        }
    }

    private async void UpdateInstall_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton { DataContext: LenovoUpdateItem item } || item.LocalPath is null) return;
        try
        {
            if (!item.IsBios)
            {
                LenovoUpdates.LaunchDriverInstaller(item);
                return;
            }

            bool acOnline = await Task.Run(() => BatteryWmi.ReadDetailed().PowerOnline);
            if (!acOnline)
            {
                WpfMessageBox.Show(this, "BIOS 업데이트는 AC 전원 연결이 필요합니다. 전원 연결 후 다시 시도하세요.", "BIOS 업데이트", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string warning = "BIOS 업데이트 — AC 전원 연결 필수, 공식 업데이터로 직접 진행";
            var choice = BiosUpdateDialog.Show(this, warning);
            if (choice == BiosUpdateDialogChoice.OpenInstaller)
                Process.Start(new ProcessStartInfo(item.LocalPath) { UseShellExecute = true });
            else if (choice == BiosUpdateDialogChoice.OpenFolder)
                await Task.Run(LenovoUpdates.OpenDownloadsFolder);
        }
        catch (Exception ex) { WpfMessageBox.Show(this, ex.Message, "업데이트 실행 실패", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private async void OpenDownloads_Click(object sender, RoutedEventArgs e)
    {
        try { await Task.Run(LenovoUpdates.OpenDownloadsFolder); }
        catch (Exception ex) { _state.ErrorMessage = ex.Message; }
    }

    // ==================== DEVICE DIAGNOSTICS & HARDWARE TESTS ====================

    private void RunDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (_diagnosticsCts is not null) return;
        _diagnosticsCts = new CancellationTokenSource();
        RunDiagnosticsButton.IsEnabled = false;
        CancelDiagnosticsButton.IsEnabled = true;
        DiagnosticsStatus.Text = "하드웨어 진단 중...";
        DiagnosticsDetails.Visibility = Visibility.Collapsed;
        _ = RunDiagnosticsCoreAsync(_diagnosticsCts);
    }

    private async Task RunDiagnosticsCoreAsync(CancellationTokenSource source)
    {
        try
        {
            DiagnosticsResult result = await Diagnostics.RunAsync(source.Token);
            var text = new StringBuilder();
            if (result.Disks.Count == 0) text.AppendLine("저장 장치를 찾지 못했습니다.");
            foreach (var disk in result.Disks)
            {
                text.AppendLine($"{disk.Model} · {disk.MediaType} · {disk.Capacity}");
                text.AppendLine($"상태: {disk.Health} · {disk.OperationalStatus}");
                if (disk.Temperature is not null) text.AppendLine($"SMART 온도: {disk.Temperature}");
                if (disk.Wear is not null) text.AppendLine($"SMART 사용률: {disk.Wear}");
            }
            if (result.ReliabilityNote is not null) text.AppendLine(result.ReliabilityNote);
            text.AppendLine($"장치 관리자 오류: {result.DeviceErrors.Count}");
            foreach (var error in result.DeviceErrors) text.AppendLine($"{error.Name} · 오류 코드 {error.ErrorCode}");
            DiagnosticsDetails.Text = text.ToString().TrimEnd();
            DiagnosticsDetails.Visibility = Visibility.Visible;
            DiagnosticsStatus.Text = $"진단 완료 · {DateTime.Now:G}";
        }
        catch (OperationCanceledException) { DiagnosticsStatus.Text = "진단을 취소했습니다."; }
        catch (Exception ex) { DiagnosticsStatus.Text = $"진단 실패: {ex.Message}"; }
        finally
        {
            source.Dispose();
            if (ReferenceEquals(_diagnosticsCts, source)) _diagnosticsCts = null;
            RunDiagnosticsButton.IsEnabled = true;
            CancelDiagnosticsButton.IsEnabled = false;
        }
    }

    private void CancelDiagnostics_Click(object sender, RoutedEventArgs e) => _diagnosticsCts?.Cancel();
    private void PixelTest_Click(object sender, RoutedEventArgs e) => new DisplayPixelTestWindow { Owner = this }.ShowDialog();
    private void KeyboardTest_Click(object sender, RoutedEventArgs e) => new KeyboardTestWindow { Owner = this }.ShowDialog();

    private async void AudioTest_Click(object sender, RoutedEventArgs e)
    {
        AudioTestButton.IsEnabled = false;
        try
        {
            await Diagnostics.PlayStereoTestAsync();
        }
        catch (Exception ex) { WpfMessageBox.Show(this, $"오디오 테스트 실패: {ex.Message}", "하드웨어 확인", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally { AudioTestButton.IsEnabled = true; }
    }

    private void Quit_Click(object sender, RoutedEventArgs e)
    {
        if (WpfApplication.Current is App app)
            app.Quit();
    }

    // ==================== DEVELOPER HARDWARE VERIFICATION ====================

    private async Task RefreshVerificationStatesAsync()
    {
        foreach (string feature in HardwareVerificationService.Features)
        {
            HardwareVerificationPlan plan = await Task.Run(() => _verification.Prepare(feature));
            var (status, result) = VerificationLabels(feature);
            status.Text = $"쓰기 구현됨 · 현재: {plan.CurrentDisplay} · 상태: {plan.Status}";
            if (plan.Status == HardwareVerificationStatus.Unsupported) result.Text = "UNSUPPORTED";
            else if (plan.Status == HardwareVerificationStatus.Inconclusive) result.Text = "INCONCLUSIVE";
        }
    }

    private async void VerifyHardware_Click(object sender, RoutedEventArgs e)
    {
        if (_verificationRunning || sender is not WpfButton { Tag: string feature }) return;
        _verificationRunning = true;
        var buttons = new[] { VerifyRapidButton, VerifyBacklightButton, VerifyPowerButton, VerifyRefreshButton, VerifyBrightnessButton, VerifyFnLockButton, VerifyUsbButton, VerifyThermalButton };
        foreach (var button in buttons) button.IsEnabled = false;
        VerificationRunStatus.Text = $"{feature}: 상태 확인 중...";
        try
        {
            var plan = await Task.Run(() => _verification.Prepare(feature));
            var (statusText, resultText) = VerificationLabels(feature);
            statusText.Text = $"쓰기 구현됨 · 현재: {plan.CurrentDisplay} · 제안: {plan.RequestedDisplay} · 상태: {plan.Status}";
            if (plan.Status != HardwareVerificationStatus.Ready)
            {
                var nonRun = await _verification.ExecuteAsync(plan, approved: false);
                resultText.Text = nonRun.Status.ToString().ToUpperInvariant();
                VerificationRunStatus.Text = $"{feature}: {nonRun.Message}";
                return;
            }

            string prompt = $"Hardware verification will temporarily change {feature} from {plan.CurrentDisplay} to {plan.RequestedDisplay}, read back the result, and restore {plan.CurrentDisplay}.\n\nProceed with this single test?";
            bool approved = WpfMessageBox.Show(this, prompt, "Hardware verification approval", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
            var result = await _verification.ExecuteAsync(plan, approved);
            resultText.Text = result.Status.ToString().ToUpperInvariant();
            VerificationRunStatus.Text = $"{result.Feature}: {result.Status.ToString().ToUpperInvariant()} · {result.Message} · restored: {result.Restored}";
            if (result.Message.Contains("CRITICAL", StringComparison.OrdinalIgnoreCase))
                WpfMessageBox.Show(this, result.Message, "Hardware restoration failed", MessageBoxButton.OK, MessageBoxImage.Error);
            await _state.RefreshAsync(force: true);
        }
        catch (Exception ex)
        {
            VerificationRunStatus.Text = $"FAIL · {ex.Message}";
        }
        finally
        {
            foreach (var button in buttons) button.IsEnabled = true;
            _verificationRunning = false;
        }
    }

    private (TextBlock Status, TextBlock Result) VerificationLabels(string feature) => feature.ToLowerInvariant() switch
    {
        "rapid" => (VerifyRapidStatus, VerifyRapidResult),
        "backlight" => (VerifyBacklightStatus, VerifyBacklightResult),
        "power" => (VerifyPowerStatus, VerifyPowerResult),
        "refresh" => (VerifyRefreshStatus, VerifyRefreshResult),
        "fnlock" => (VerifyFnLockStatus, VerifyFnLockResult),
        "usb" => (VerifyUsbStatus, VerifyUsbResult),
        "thermal" => (VerifyThermalStatus, VerifyThermalResult),
        _ => (VerifyBrightnessStatus, VerifyBrightnessResult)
    };

    private void LoadVerificationHistory()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenVantage", "hardware-verification.jsonl");
        if (!File.Exists(path)) return;
        try
        {
            foreach (string line in File.ReadLines(path))
            {
                using var row = JsonDocument.Parse(line);
                string feature = row.RootElement.GetProperty("Feature").GetString() ?? "";
                var status = row.RootElement.GetProperty("Status");
                string label = status.ValueKind == JsonValueKind.String ? status.GetString() ?? "" : ((HardwareVerificationStatus)status.GetInt32()).ToString();
                VerificationLabels(feature).Result.Text = label.ToUpperInvariant();
            }
        }
        catch (Exception ex) { VerificationRunStatus.Text = $"Verification history could not be read: {ex.Message}"; }
    }
}
