using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenVantage.Hardware;
using OpenVantage.Localization;
using OpenVantage.State;
using OpenVantage.UI;

namespace OpenVantage;

public partial class DesktopWidgetWindow : Window
{
    private const double DragThresholdDip = 4.0;

    private readonly AppState _state;
    private readonly DispatcherTimer _fullscreenTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };

    private WidgetSettingsData _settings;
    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private IDisposable? _consumerLease;
    private WidgetMetricKind[] _activeLeaseMetrics = [];

    private bool _userEnabled;
    private bool _hiddenByFullscreen;
    private bool _pointerDown;
    private bool _dragStarted;
    private bool _isDragging;
    private System.Windows.Point _pressScreenPx;
    private double _lastScaleFactor = 1.0;

    public DesktopWidgetWindow(AppState state)
    {
        _state = state;
        _settings = state.WidgetSettings.Normalize();
        DataContext = _state;
        InitializeComponent();

        _state.PropertyChanged += OnStatePropertyChanged;
        LocalizationManager.LanguageChanged += OnLanguageChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _fullscreenTimer.Tick += OnFullscreenTimerTick;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        IsVisibleChanged += OnIsVisibleChanged;
        SizeChanged += OnSizeChanged;
        Closed += OnClosed;

        ApplySettings(_settings);
    }

    public void SetOverlayEnabled(bool enabled)
    {
        _userEnabled = enabled;
        _hiddenByFullscreen = false;

        if (enabled)
        {
            ApplySettings(_state.WidgetSettings);
            if (_settings.OverlayAutoHideFullscreen && IsMonitorFullscreen())
            {
                _hiddenByFullscreen = true;
                Hide();
            }
            else
            {
                ShowWithoutActivating();
            }
        }
        else
        {
            Hide();
        }

        UpdateFullscreenTimer();
    }

    public void ApplySettings(WidgetSettingsData settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings.Normalize();

        WindowChrome.ApplyWidgetThemeResources(RootBorder, _settings.ThemeMode, _settings.OverlayOpacity, transparentTaskbar: false);
        OverlayScaleTransform.ScaleX = _settings.OverlayScale;
        OverlayScaleTransform.ScaleY = _settings.OverlayScale;
        Topmost = _settings.OverlayTopmost;

        if (_hwnd != IntPtr.Zero)
        {
            WindowChrome.ApplyBackdrop(this, isFlyout: true, themeMode: _settings.ThemeMode);
            MonitorHelper.ApplyOverlayStyles(_hwnd, _settings.OverlayClickThrough);
        }

        ApplyLayoutChrome();
        RebuildContent();
        UpdateTooltip();

        if (IsVisible)
            SyncConsumerLease();

        UpdateFullscreenTimer();

        if (!_isDragging && (IsLoaded || !_settings.OverlayLeft.HasValue || !_settings.OverlayTop.HasValue || _settings.OverlayCornerSnap != OverlayCornerSnap.None))
            RecoverPosition(snap: false);
    }

    public void RefreshBackdrop()
    {
        WindowChrome.ApplyWidgetThemeResources(RootBorder, _settings.ThemeMode, _settings.OverlayOpacity, transparentTaskbar: false);
        if (_hwnd != IntPtr.Zero)
            WindowChrome.ApplyBackdrop(this, isFlyout: true, themeMode: _settings.ThemeMode);
        RebuildContent();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        WindowChrome.ApplyBackdrop(this, isFlyout: true, themeMode: _settings.ThemeMode);
        MonitorHelper.ApplyOverlayStyles(_hwnd, _settings.OverlayClickThrough);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateDpiScale();
        RecoverPosition(snap: false);
        RebuildContent();
        UpdateTooltip();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            SyncConsumerLease();
            RebuildContent();
            UpdateTooltip();
        }
        else
        {
            ReleaseConsumerLease();
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsLoaded || _isDragging || !IsVisible)
            return;

        if (_settings.OverlayCornerSnap != OverlayCornerSnap.None)
            RecoverPosition(snap: false);
        else
            ClampCurrentPositionToMonitor();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _fullscreenTimer.Stop();
        _fullscreenTimer.Tick -= OnFullscreenTimerTick;
        _state.PropertyChanged -= OnStatePropertyChanged;
        LocalizationManager.LanguageChanged -= OnLanguageChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _hwndSource?.RemoveHook(WndProc);
        ReleaseConsumerLease();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            RebuildContent();
            UpdateTooltip();
        });

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == MonitorHelper.WmMouseActivate)
        {
            handled = true;
            return new IntPtr(MonitorHelper.MaNoActivate);
        }

        if (msg == MonitorHelper.WmDpiChanged)
        {
            Dispatcher.BeginInvoke(() =>
            {
                UpdateDpiScale();
                RecoverPosition(snap: false);
            });
        }
        else if (msg == MonitorHelper.WmDisplayChange)
        {
            Dispatcher.BeginInvoke(() => RecoverPosition(snap: false));
        }

        return IntPtr.Zero;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() => RecoverPosition(snap: false));

    private void OnStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!IsVisible)
            return;

        if (string.IsNullOrEmpty(e.PropertyName)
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
            or nameof(AppState.HasLoadedOnce))
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (!IsVisible) return;
                RebuildContent();
                UpdateTooltip();
            });
        }
    }

    private void OnFullscreenTimerTick(object? sender, EventArgs e)
    {
        if (!_userEnabled || !_settings.OverlayAutoHideFullscreen)
        {
            _fullscreenTimer.Stop();
            return;
        }

        bool fullscreen = IsMonitorFullscreen();
        if (fullscreen && IsVisible)
        {
            _hiddenByFullscreen = true;
            Hide();
            AppLogger.Default.Debug("DesktopOverlay", "Hidden automatically due to fullscreen application.");
        }
        else if (!fullscreen && _hiddenByFullscreen)
        {
            _hiddenByFullscreen = false;
            ShowWithoutActivating();
            AppLogger.Default.Debug("DesktopOverlay", "Restored after fullscreen application exited.");
        }
    }

    private bool IsMonitorFullscreen()
    {
        IntPtr monitor = _hwnd != IntPtr.Zero
            ? MonitorHelper.GetMonitorHandleForWindow(_hwnd)
            : MonitorHelper.GetPrimaryTaskbarMonitorHandle();
        return MonitorHelper.IsFullscreenAppActiveOnMonitor(monitor);
    }

    private void UpdateFullscreenTimer()
    {
        if (_userEnabled && _settings.OverlayAutoHideFullscreen)
        {
            if (!_fullscreenTimer.IsEnabled)
                _fullscreenTimer.Start();
        }
        else
        {
            _fullscreenTimer.Stop();
            if (_userEnabled && _hiddenByFullscreen)
            {
                _hiddenByFullscreen = false;
                ShowWithoutActivating();
            }
        }
    }

    private void ShowWithoutActivating()
    {
        ShowActivated = false;
        if (!IsVisible)
            Show();
        if (_hwnd != IntPtr.Zero)
        {
            MonitorHelper.ApplyOverlayStyles(_hwnd, _settings.OverlayClickThrough);
            MonitorHelper.ShowWindowNoActivate(_hwnd);
        }
    }

    private void SyncConsumerLease()
    {
        WidgetMetricKind[] metrics = GetEffectiveMetrics();
        if (_consumerLease is not null && _activeLeaseMetrics.SequenceEqual(metrics))
            return;

        ReleaseConsumerLease();
        _activeLeaseMetrics = metrics;
        _consumerLease = _state.AcquireConsumer("DesktopOverlay", metrics);
    }

    private void ReleaseConsumerLease()
    {
        _consumerLease?.Dispose();
        _consumerLease = null;
        _activeLeaseMetrics = [];
    }

    private WidgetMetricKind[] GetEffectiveMetrics()
    {
        if (_settings.OverlayLayout == OverlayLayout.Compact)
            return [WidgetMetricKind.BatteryPercent, WidgetMetricKind.BatteryPower];

        return _settings.OverlayMetrics.Count > 0
            ? _settings.OverlayMetrics.ToArray()
            : [WidgetMetricKind.BatteryPercent];
    }

    private void ApplyLayoutChrome()
    {
        RootBorder.CornerRadius = new CornerRadius(_settings.OverlayCornerRadius);

        switch (_settings.OverlayLayout)
        {
            case OverlayLayout.Vertical:
                RootBorder.Padding = new Thickness(11, 8, 11, 8);
                RootBorder.MinHeight = 0;
                HorizontalPanel.Visibility = Visibility.Collapsed;
                VerticalPanel.Visibility = Visibility.Visible;
                CompactPanel.Visibility = Visibility.Collapsed;
                break;

            case OverlayLayout.Compact:
                RootBorder.Padding = new Thickness(10, 4, 10, 4);
                RootBorder.MinHeight = 28;
                HorizontalPanel.Visibility = Visibility.Collapsed;
                VerticalPanel.Visibility = Visibility.Collapsed;
                CompactPanel.Visibility = Visibility.Visible;
                break;

            default:
                RootBorder.Padding = new Thickness(11, 5, 11, 5);
                RootBorder.MinHeight = 30;
                HorizontalPanel.Visibility = Visibility.Visible;
                VerticalPanel.Visibility = Visibility.Collapsed;
                CompactPanel.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private void RebuildContent()
    {
        UpdateCompactIndicator();

        if (_settings.OverlayLayout == OverlayLayout.Compact)
            return;

        WidgetMetricKind[] metrics = GetEffectiveMetrics();

        if (_settings.OverlayLayout == OverlayLayout.Horizontal)
        {
            HorizontalPanel.Children.Clear();
            bool hasItem = false;
            foreach (WidgetMetricKind kind in metrics)
            {
                UIElement? item = BuildHorizontalMetric(kind);
                if (item is null) continue;

                if (hasItem)
                    HorizontalPanel.Children.Add(CreateHorizontalDivider());

                HorizontalPanel.Children.Add(item);
                hasItem = true;
            }

            if (!hasItem)
                HorizontalPanel.Children.Add(BuildHorizontalMetric(WidgetMetricKind.BatteryPercent)!);
        }
        else
        {
            VerticalPanel.Children.Clear();
            bool first = true;
            foreach (WidgetMetricKind kind in metrics)
            {
                UIElement? row = BuildVerticalMetric(kind, first);
                if (row is null) continue;
                VerticalPanel.Children.Add(row);
                first = false;
            }

            if (VerticalPanel.Children.Count == 0)
                VerticalPanel.Children.Add(BuildVerticalMetric(WidgetMetricKind.BatteryPercent, true)!);
        }
    }

    private void UpdateCompactIndicator()
    {
        System.Windows.Media.Brush? dotBrush = ResolveStatusDotBrush();
        if (dotBrush is not null)
        {
            CompactStatusDot.Fill = dotBrush;
            CompactStatusDot.Visibility = Visibility.Visible;
        }
        else
        {
            CompactStatusDot.Visibility = Visibility.Collapsed;
        }
    }

    private UIElement? BuildHorizontalMetric(WidgetMetricKind kind)
    {
        switch (kind)
        {
            case WidgetMetricKind.BatteryPercent:
            {
                var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                System.Windows.Media.Brush? dotBrush = ResolveStatusDotBrush();
                if (dotBrush is not null)
                {
                    panel.Children.Add(new Ellipse
                    {
                        Width = 6,
                        Height = 6,
                        Fill = dotBrush,
                        Margin = new Thickness(0, 0, 5, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
                panel.Children.Add(CreateMetricText(_state.BatteryPercentText, 12.5, FontWeights.SemiBold, "PrimaryTextBrush"));
                return panel;
            }

            case WidgetMetricKind.BatteryPower:
            {
                string brushKey = _state.Charging ? "ChargingBrush" : "SecondaryTextBrush";
                return CreateMetricText(_state.BatteryPowerCompactText, 12, FontWeights.Normal, brushKey);
            }

            case WidgetMetricKind.BatteryEta:
            {
                string eta = _state.BatteryEtaText;
                if (string.IsNullOrWhiteSpace(eta)) return null;
                return CreateMetricText(eta, 11.5, FontWeights.Normal, "SecondaryTextBrush");
            }

            case WidgetMetricKind.CpuUsage:
                return CreateLabeledInlineMetric("CPU", _state.CpuText);

            case WidgetMetricKind.RamUsage:
                return CreateLabeledInlineMetric("RAM", FormatRamPercentText());

            case WidgetMetricKind.RefreshRate:
                return CreateMetricText(_state.RefreshRate > 0 ? $"{_state.RefreshRate}Hz" : "--", 12, FontWeights.Normal, "SecondaryTextBrush");

            case WidgetMetricKind.ThermalMode:
            {
                if (!_state.ThermalModeSupported) return null;
                return CreateMetricText(FormatThermalShort(_state.ThermalMode), 11.5, FontWeights.Normal, "SecondaryTextBrush");
            }

            default:
                return null;
        }
    }

    private UIElement? BuildVerticalMetric(WidgetMetricKind kind, bool isFirst)
    {
        string label;
        string value;
        double? percent = null;
        string? progressBrushKey = null;

        switch (kind)
        {
            case WidgetMetricKind.BatteryPercent:
                label = LocalizationManager.Get("Str_Battery");
                value = _state.BatteryPercentText;
                percent = _state.HasLoadedOnce ? Math.Clamp(_state.BatteryPercent, 0, 100) : 0;
                progressBrushKey = _state.Charging ? "ChargingBrush" : (_state.ConservationEnabled ? "ConservationBrush" : "AccentBrush");
                break;

            case WidgetMetricKind.BatteryPower:
                label = LocalizationManager.Get(_state.Charging ? "Str_Battery_ChargePower" : "Str_Battery_DischargePower");
                value = _state.BatteryPowerCompactText;
                break;

            case WidgetMetricKind.BatteryEta:
                if (string.IsNullOrWhiteSpace(_state.BatteryEtaText)) return null;
                label = LocalizationManager.Get("Str_Battery_EstimatedTime");
                value = _state.BatteryEtaText;
                break;

            case WidgetMetricKind.CpuUsage:
                label = "CPU";
                value = _state.CpuText;
                percent = _state.HasLoadedOnce ? Math.Clamp(_state.CpuPercent, 0, 100) : 0;
                progressBrushKey = "AccentBrush";
                break;

            case WidgetMetricKind.RamUsage:
                label = "RAM";
                value = _state.HasLoadedOnce && _state.RamTotalGB > 0
                    ? $"{_state.RamUsedGB:F1} / {_state.RamTotalGB:F0} GB"
                    : "--";
                percent = _state.HasLoadedOnce && _state.RamTotalGB > 0
                    ? Math.Clamp(_state.RamUsedGB * 100.0 / _state.RamTotalGB, 0, 100)
                    : 0;
                progressBrushKey = "AccentBrush";
                break;

            case WidgetMetricKind.RefreshRate:
                label = LocalizationManager.Get("Str_QuickPanel_RefreshRate");
                value = _state.RefreshRateText;
                break;

            case WidgetMetricKind.ThermalMode:
                if (!_state.ThermalModeSupported) return null;
                label = LocalizationManager.Get("Str_Metric_ThermalMode");
                value = FormatThermalShort(_state.ThermalMode);
                break;

            default:
                return null;
        }

        var container = new StackPanel
        {
            Margin = isFirst ? new Thickness(0) : new Thickness(0, 6, 0, 0)
        };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labelBlock = CreateMetricText(label, 11.5, FontWeights.Normal, "SecondaryTextBrush");
        Grid.SetColumn(labelBlock, 0);
        row.Children.Add(labelBlock);

        var valueBlock = CreateMetricText(value, 12, FontWeights.SemiBold, "PrimaryTextBrush");
        valueBlock.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(valueBlock, 1);
        row.Children.Add(valueBlock);

        container.Children.Add(row);

        if (percent is double p)
        {
            var bar = new System.Windows.Controls.ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = p,
                Height = 3,
                Margin = new Thickness(0, 4, 0, 0)
            };

            if (TryFindResource("CompactProgressBar") is Style barStyle)
                bar.Style = barStyle;

            if (progressBrushKey is not null)
                bar.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, progressBrushKey);

            container.Children.Add(bar);
        }

        return container;
    }

    private StackPanel CreateLabeledInlineMetric(string label, string value)
    {
        var panel = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        var labelText = CreateMetricText(label, 11, FontWeights.Normal, "TertiaryTextBrush");
        labelText.Margin = new Thickness(0, 0, 4, 0);
        panel.Children.Add(labelText);
        panel.Children.Add(CreateMetricText(value, 12, FontWeights.Medium, "PrimaryTextBrush"));
        return panel;
    }

    private Border CreateHorizontalDivider()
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

    private TextBlock CreateMetricText(string text, double fontSize, FontWeight weight, string brushResourceKey)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = weight,
            VerticalAlignment = VerticalAlignment.Center
        };
        Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
        if (TryFindResource("AppFont") is System.Windows.Media.FontFamily font)
            tb.FontFamily = font;
        tb.SetResourceReference(TextBlock.ForegroundProperty, brushResourceKey);
        return tb;
    }

    private System.Windows.Media.Brush? ResolveStatusDotBrush()
    {
        if (_state.IsDataStale && _state.HasLoadedOnce)
            return RootBorder.TryFindResource("StaleIndicatorBrush") as System.Windows.Media.Brush;
        if (_state.Charging)
            return RootBorder.TryFindResource("ChargingBrush") as System.Windows.Media.Brush;
        if (_state.ConservationEnabled)
            return RootBorder.TryFindResource("ConservationBrush") as System.Windows.Media.Brush;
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

    private void UpdateTooltip()
    {
        var lines = new List<string>
        {
            $"{LocalizationManager.Get("Str_Battery")} {_state.BatteryPercentText} · {_state.BatteryStateText}"
        };

        if (!string.IsNullOrWhiteSpace(_state.BatteryEtaText))
            lines.Add(_state.BatteryEtaText);

        lines.Add($"CPU {_state.CpuText} · RAM {_state.RamText} · {LocalizationManager.Get("Str_QuickPanel_Display")} {_state.RefreshRateText}");

        if (_state.ThermalModeSupported)
            lines.Add($"{LocalizationManager.Get("Str_Metric_ThermalMode")}: {FormatThermalShort(_state.ThermalMode)}");

        if (_state.IsDataStale && _state.HasLoadedOnce)
            lines.Add(LocalizationManager.Get("Str_Tooltip_Stale"));

        lines.Add(LocalizationManager.Get(_settings.OverlayLockPosition
            ? "Str_Tooltip_OverlayLocked"
            : "Str_Tooltip_OverlayUnlocked"));

        RootBorder.ToolTip = string.Join(Environment.NewLine, lines);
    }

    private void RecoverPosition(bool snap)
    {
        double width = ActualWidth > 0 ? ActualWidth : 180;
        double height = ActualHeight > 0 ? ActualHeight : 34;

        var monitors = MonitorHelper.EnumerateMonitors();
        if (_settings.OverlayCornerSnap != OverlayCornerSnap.None)
        {
            MonitorDescriptor target = MonitorHelper.ResolveTargetMonitor(
                _settings.OverlayLeft,
                _settings.OverlayTop,
                width,
                height,
                monitors,
                _settings.PreferredMonitorDevice);
            var (cornerLeft, cornerTop) = MonitorHelper.ComputeCornerPosition(
                _settings.OverlayCornerSnap,
                width,
                height,
                target.WorkAreaDip);
            Left = cornerLeft;
            Top = cornerTop;
            return;
        }

        var (left, top, _) = MonitorHelper.RecoverBounds(
            _settings.OverlayLeft,
            _settings.OverlayTop,
            width,
            height,
            monitors,
            _settings.PreferredMonitorDevice);

        if (snap && _settings.OverlaySnapToEdges)
        {
            var monitor = MonitorHelper.GetMonitorContainingRect(new Rect(left, top, width, height), monitors);
            (left, top) = MonitorHelper.SnapToEdges(left, top, width, height, monitor.WorkAreaDip, thresholdDip: 18);
        }

        Left = left;
        Top = top;
    }

    private void ClampCurrentPositionToMonitor()
    {
        double width = ActualWidth > 0 ? ActualWidth : 180;
        double height = ActualHeight > 0 ? ActualHeight : 34;
        var monitors = MonitorHelper.EnumerateMonitors();
        var monitor = MonitorHelper.GetMonitorContainingRect(new Rect(Left, Top, width, height), monitors);
        var (clampedLeft, clampedTop) = WindowChrome.ClampWindowPosition(
            Left,
            Top,
            width,
            height,
            monitor.WorkAreaDip.Left,
            monitor.WorkAreaDip.Top,
            monitor.WorkAreaDip.Right,
            monitor.WorkAreaDip.Bottom);

        Left = clampedLeft;
        Top = clampedTop;
    }

    private void UpdateDpiScale()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        _lastScaleFactor = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
            return;

        _pointerDown = true;
        _dragStarted = false;
        _pressScreenPx = PointToScreen(e.GetPosition(this));
        RootBorder.CaptureMouse();
        e.Handled = true;
    }

    private void Root_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_pointerDown || _dragStarted || e.LeftButton != MouseButtonState.Pressed)
            return;

        if (_settings.OverlayLockPosition)
            return;

        System.Windows.Point currentScreenPx = PointToScreen(e.GetPosition(this));
        double thresholdPx = DragThresholdDip * _lastScaleFactor;
        if (Math.Abs(currentScreenPx.X - _pressScreenPx.X) < thresholdPx
            && Math.Abs(currentScreenPx.Y - _pressScreenPx.Y) < thresholdPx)
        {
            return;
        }

        _dragStarted = true;
        _isDragging = true;
        if (RootBorder.IsMouseCaptured)
            RootBorder.ReleaseMouseCapture();

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // Mouse button released before DragMove started.
        }
        finally
        {
            _pointerDown = false;
            _isDragging = false;
            FinalizeDragPosition();
        }
    }

    private void Root_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        bool wasClick = _pointerDown && !_dragStarted;
        _pointerDown = false;
        _dragStarted = false;
        if (RootBorder.IsMouseCaptured)
            RootBorder.ReleaseMouseCapture();

        if (wasClick && System.Windows.Application.Current is App app)
        {
            app.ToggleQuickPanel(MonitorHelper.GetWindowScreenRectDip(this));
            e.Handled = true;
        }
    }

    private void Root_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDragging)
        {
            _pointerDown = false;
            _dragStarted = false;
        }
    }

    private void FinalizeDragPosition()
    {
        double width = ActualWidth > 0 ? ActualWidth : 180;
        double height = ActualHeight > 0 ? ActualHeight : 34;
        var monitors = MonitorHelper.EnumerateMonitors();
        var monitor = MonitorHelper.GetMonitorContainingRect(new Rect(Left, Top, width, height), monitors);

        double finalLeft;
        double finalTop;
        OverlayCornerSnap finalCorner = OverlayCornerSnap.None;
        if (_settings.OverlaySnapToEdges)
        {
            OverlayCornerSnap nearCorner = MonitorHelper.DetectCornerNear(Left, Top, width, height, monitor.WorkAreaDip, thresholdDip: 24);
            if (nearCorner != OverlayCornerSnap.None)
            {
                finalCorner = nearCorner;
                (finalLeft, finalTop) = MonitorHelper.ComputeCornerPosition(nearCorner, width, height, monitor.WorkAreaDip);
            }
            else
            {
                (finalLeft, finalTop) = MonitorHelper.SnapToEdges(Left, Top, width, height, monitor.WorkAreaDip, thresholdDip: 18);
            }
        }
        else
        {
            (finalLeft, finalTop) = WindowChrome.ClampWindowPosition(
                Left,
                Top,
                width,
                height,
                monitor.WorkAreaDip.Left,
                monitor.WorkAreaDip.Top,
                monitor.WorkAreaDip.Right,
                monitor.WorkAreaDip.Bottom);
        }

        Left = finalLeft;
        Top = finalTop;

        WidgetSettingsData updated = _state.WidgetSettings with
        {
            OverlayLeft = Math.Round(finalLeft, 1),
            OverlayTop = Math.Round(finalTop, 1),
            OverlayCornerSnap = finalCorner,
            PreferredMonitorDevice = monitor.DeviceName
        };

        try
        {
            _state.SettingsStore.Save(updated);
        }
        catch (Exception ex)
        {
            AppLogger.Default.Warning("DesktopOverlay", "Could not persist overlay position.", ex);
        }
    }
}
