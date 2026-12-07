using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenVantage.Hardware;
using OpenVantage.Localization;
using OpenVantage.State;
using OpenVantage.UI;

namespace OpenVantage;

public partial class FlyoutWindow : Window
{
    private readonly AppState _state;
    private IDisposable? _consumerLease;
    private Rect? _lastAnchorDip;
    private DateTime _lastDeactivatedHideUtc = DateTime.MinValue;
    private bool _syncingUi;
    private int[] _populatedRates = [];

    public bool IsPinned { get; private set; }
    internal bool WasJustDismissedByDeactivate => DateTime.UtcNow - _lastDeactivatedHideUtc < TimeSpan.FromMilliseconds(260);

    public FlyoutWindow(AppState state)
    {
        _state = state;
        DataContext = _state;
        InitializeComponent();

        IsPinned = _state.WidgetSettings.QuickPanelPinned;
        PopulateStaticChoices();
        SyncControls();

        _state.PropertyChanged += OnStatePropertyChanged;
        LocalizationManager.LanguageChanged += OnLanguageChanged;
        SourceInitialized += (_, _) => WindowChrome.ApplyBackdrop(this, isFlyout: true);
        Deactivated += (_, _) =>
        {
            if (!IsPinned && IsVisible)
            {
                _lastDeactivatedHideUtc = DateTime.UtcNow;
                Hide();
            }
        };
        PreviewKeyDown += OnPreviewKeyDown;
        IsVisibleChanged += OnIsVisibleChanged;
        SizeChanged += (_, _) => { if (IsVisible) PositionAnchored(); };
        Closed += OnClosed;
    }

    public void RefreshBackdrop() => WindowChrome.ApplyBackdrop(this, isFlyout: true);

    public void ShowAnchoredTo(Rect? anchorDip = null)
    {
        _lastAnchorDip = anchorDip;
        IsPinned = _state.WidgetSettings.QuickPanelPinned;
        SyncControls();
        PositionAnchored();

        if (!IsVisible)
            Show();

        PositionAnchored();
        Activate();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            _consumerLease ??= _state.AcquireConsumer("QuickPanel");
            SyncControls();
            PositionAnchored();
        }
        else
        {
            ReleaseConsumerLease();
        }
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !IsPinned)
        {
            Hide();
            e.Handled = true;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _state.PropertyChanged -= OnStatePropertyChanged;
        LocalizationManager.LanguageChanged -= OnLanguageChanged;
        ReleaseConsumerLease();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            PopulateStaticChoices();
            SyncControls();
        });

    private void ReleaseConsumerLease()
    {
        _consumerLease?.Dispose();
        _consumerLease = null;
    }

    private void PositionAnchored()
    {
        Rect anchor = _lastAnchorDip ?? MonitorHelper.GetTrayAnchorDip();
        MonitorDescriptor monitor = MonitorHelper.GetMonitorContainingRect(anchor);
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : 430;
        (Left, Top) = MonitorHelper.ComputeAnchorPopupPosition(anchor, w, h, monitor.WorkAreaDip);
    }

    private void PopulateStaticChoices()
    {
        _syncingUi = true;
        try
        {
            PowerSelector.Items.Clear();
            PowerSelector.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_Power_Battery"), Tag = nameof(PowerMode.Battery) });
            PowerSelector.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_Power_Balanced"), Tag = nameof(PowerMode.Balanced) });
            PowerSelector.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_Power_Performance"), Tag = nameof(PowerMode.Performance) });

            ThermalSelector.Items.Clear();
            ThermalSelector.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_Thermal_Intelligent"), Tag = nameof(LenovoThermalMode.Intelligent) });
            ThermalSelector.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_Thermal_Battery"), Tag = nameof(LenovoThermalMode.BatterySaving) });
            ThermalSelector.Items.Add(new ComboBoxItem { Content = LocalizationManager.Get("Str_Thermal_Performance"), Tag = nameof(LenovoThermalMode.ExtremePerformance) });
        }
        finally
        {
            _syncingUi = false;
        }
    }

    private void OnStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppState.WidgetSettings))
        {
            Dispatcher.BeginInvoke(() =>
            {
                IsPinned = _state.WidgetSettings.QuickPanelPinned;
                SyncPinButton();
            });
            return;
        }

        if (e.PropertyName == nameof(AppState.ErrorMessage))
        {
            Dispatcher.BeginInvoke(() =>
                ErrorText.Visibility = string.IsNullOrWhiteSpace(_state.ErrorMessage) ? Visibility.Collapsed : Visibility.Visible);
            return;
        }

        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName is nameof(AppState.SupportedRefreshRates)
            or nameof(AppState.RefreshRate)
            or nameof(AppState.PowerMode)
            or nameof(AppState.ConservationEnabled)
            or nameof(AppState.RapidChargeEnabled)
            or nameof(AppState.KeyboardBacklightLevel)
            or nameof(AppState.KeyboardBacklightSupported)
            or nameof(AppState.Brightness)
            or nameof(AppState.BrightnessSupported)
            or nameof(AppState.ThermalMode)
            or nameof(AppState.ThermalModeSupported)
            or nameof(AppState.ThermalModeControlEnabled)
            or nameof(AppState.AlwaysOnUsbEnabled)
            or nameof(AppState.AlwaysOnUsbControlEnabled)
            or nameof(AppState.BatteryEtaText)
            or nameof(AppState.IsDataStale)
            or nameof(AppState.IsBusyWriting)
            or nameof(AppState.HasLoadedOnce))
        {
            Dispatcher.BeginInvoke(SyncControls);
        }
    }

    private void SyncControls()
    {
        _syncingUi = true;
        try
        {
            SyncPinButton();

            StaleBadge.Visibility = _state.HasLoadedOnce && _state.IsDataStale
                ? Visibility.Visible
                : Visibility.Collapsed;
            BatteryEtaReadout.Visibility = string.IsNullOrWhiteSpace(_state.BatteryEtaText)
                ? Visibility.Collapsed
                : Visibility.Visible;

            if (_state.SupportedRefreshRates.Length > 0 && !_populatedRates.SequenceEqual(_state.SupportedRefreshRates))
            {
                _populatedRates = _state.SupportedRefreshRates;
                RefreshSelector.Items.Clear();
                foreach (int hz in _populatedRates)
                    RefreshSelector.Items.Add(new ComboBoxItem { Content = $"{hz} Hz", Tag = hz.ToString() });
            }

            bool busy = _state.IsBusyWriting;

            bool conservationSupported = _state.Capabilities.Get(FeatureIds.ConservationMode)?.State != FeatureSupportState.Unsupported;
            ConservationToggle.IsChecked = _state.ConservationEnabled;
            ConservationToggle.IsEnabled = !busy && conservationSupported;
            ConservationSubtext.Text = !conservationSupported
                ? LocalizationManager.Get("Str_Unsupported")
                : LocalizationManager.Get(_state.ConservationEnabled ? "Str_On" : "Str_Off");

            bool rapidSupported = _state.Capabilities.Get(FeatureIds.RapidCharge)?.State != FeatureSupportState.Unsupported;
            RapidToggle.IsChecked = _state.RapidChargeEnabled;
            RapidToggle.IsEnabled = !busy && rapidSupported;
            RapidSubtext.Text = !rapidSupported
                ? LocalizationManager.Get("Str_Unsupported")
                : LocalizationManager.Get(_state.RapidChargeEnabled ? "Str_On" : "Str_Off");

            UsbToggle.IsChecked = _state.AlwaysOnUsbEnabled;
            UsbToggle.IsEnabled = !busy && _state.AlwaysOnUsbControlEnabled;
            UsbSubtext.Text = !_state.AlwaysOnUsbSupported
                ? LocalizationManager.Get("Str_Unsupported")
                : (!_state.AlwaysOnUsbControlEnabled
                    ? LocalizationManager.Get("Str_VerificationNeeded")
                    : LocalizationManager.Get(_state.AlwaysOnUsbEnabled ? "Str_On" : "Str_Off"));

            BacklightToggle.IsChecked = _state.KeyboardBacklightSupported && _state.KeyboardBacklightLevel > 0;
            BacklightToggle.IsEnabled = !busy && _state.KeyboardBacklightSupported;
            BacklightSubtext.Text = !_state.KeyboardBacklightSupported
                ? LocalizationManager.Get("Str_Unsupported")
                : FormatBacklightLevel(_state.KeyboardBacklightLevel);

            if (_state.BrightnessSupported)
            {
                if (Math.Abs(BrightnessSlider.Value - _state.Brightness) >= 1)
                    BrightnessSlider.Value = _state.Brightness;
                BrightnessValue.Text = $"{_state.Brightness}%";
            }

            PowerSelector.IsEnabled = !busy;
            SelectTag(PowerSelector, _state.PowerMode.ToString());

            ThermalSelector.IsEnabled = !busy && _state.ThermalModeControlEnabled;
            SelectTag(ThermalSelector, _state.ThermalMode?.ToString() ?? "");

            RefreshSelector.IsEnabled = !busy && _state.SupportedRefreshRates.Length > 0;
            if (_state.RefreshRate > 0)
                SelectTag(RefreshSelector, _state.RefreshRate.ToString());

            ErrorText.Visibility = string.IsNullOrWhiteSpace(_state.ErrorMessage)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
        finally
        {
            _syncingUi = false;
        }
    }

    private void SyncPinButton()
    {
        PinToggle.IsChecked = IsPinned;
        PinToggle.Content = IsPinned ? "\uE840" : "\uE718";
        PinToggle.ToolTip = LocalizationManager.Get(IsPinned ? "Str_QuickPanel_Unpin" : "Str_QuickPanel_Pin");
    }

    private static string FormatBacklightLevel(int level) => level switch
    {
        1 => LocalizationManager.Get("Str_BacklightLow"),
        2 => LocalizationManager.Get("Str_BacklightHigh"),
        _ => LocalizationManager.Get("Str_Off")
    };

    private static void SelectTag(System.Windows.Controls.ComboBox box, string tag)
    {
        box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag?.ToString(), tag));
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingUi) return;
        IsPinned = PinToggle.IsChecked == true;
        SyncPinButton();
        try
        {
            _state.SettingsStore.Save(_state.WidgetSettings with { QuickPanelPinned = IsPinned });
        }
        catch (Exception ex)
        {
            AppLogger.Default.Warning("QuickPanel", "Could not persist pin preference.", ex);
        }
    }

    private async void Conservation_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || _state.IsBusyWriting || ConservationToggle.IsChecked is not bool enabled) return;
        try { await _state.SetConservationAsync(enabled); }
        finally { SyncControls(); }
    }

    private async void Rapid_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || _state.IsBusyWriting || RapidToggle.IsChecked is not bool enabled) return;
        try { await _state.SetRapidChargeAsync(enabled); }
        finally { SyncControls(); }
    }

    private async void Usb_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || _state.IsBusyWriting || UsbToggle.IsChecked is not bool enabled) return;
        try { await _state.SetAlwaysOnUsbAsync(enabled); }
        finally { SyncControls(); }
    }

    private async void Backlight_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || _state.IsBusyWriting || !_state.KeyboardBacklightSupported) return;
        int nextLevel = (_state.KeyboardBacklightLevel + 1) % 3;
        try { await _state.SetBacklightLevelAsync(nextLevel); }
        finally { SyncControls(); }
    }

    private async void Power_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || _state.IsBusyWriting || PowerSelector.SelectedItem is not ComboBoxItem item) return;
        if (!Enum.TryParse(item.Tag?.ToString(), out PowerMode mode) || mode == _state.PowerMode) return;
        try { await _state.SetPowerModeAsync(mode); }
        finally { SyncControls(); }
    }

    private async void Thermal_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || _state.IsBusyWriting || ThermalSelector.SelectedItem is not ComboBoxItem item) return;
        if (!Enum.TryParse(item.Tag?.ToString(), out LenovoThermalMode mode) || mode == _state.ThermalMode) return;
        try { await _state.SetThermalModeAsync(mode); }
        finally { SyncControls(); }
    }

    private async void Refresh_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || _state.IsBusyWriting || RefreshSelector.SelectedItem is not ComboBoxItem item) return;
        if (!int.TryParse(item.Tag?.ToString(), out int hz) || hz <= 0 || hz == _state.RefreshRate) return;
        try { await _state.SetRefreshRateAsync(hz); }
        finally { SyncControls(); }
    }

    private void Brightness_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingUi || !IsLoaded || !_state.BrightnessSupported) return;
        int target = (int)Math.Round(e.NewValue);
        BrightnessValue.Text = $"{target}%";
        _state.SetBrightnessDebounced(target);
    }

    private void OpenApp_Click(object sender, RoutedEventArgs e)
    {
        if (!IsPinned) Hide();
        if (System.Windows.Application.Current is App app)
            app.ShowMain();
    }
}
