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

public enum TaskbarIntegrationMode
{
    Disabled,
    TaskbarAlignedOverlay,
    HiddenFallbackToTray
}

public partial class TaskbarMonitorWindow : Window
{
    private static readonly System.Windows.Media.SolidColorBrush HitTestTransparentBrush = CreateHitTestBrush();

    private readonly AppState _state;
    private readonly DispatcherTimer _geometryTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _zOrderTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _debounceTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };

    private WidgetSettingsData _settings;
    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private uint _taskbarCreatedMessage;
    private MonitorHelper.WinEventDelegate? _foregroundHookDelegate;
    private IntPtr _foregroundHook;
    private IDisposable? _consumerLease;
    private WidgetMetricKind[] _activeLeaseMetrics = [];
    private CancellationTokenSource? _recoveryCts;

    private bool _enabled;
    private bool _closed;
    private int _consecutiveGapMisses;
    private Rect _lastPlacementPx = Rect.Empty;
    private TaskbarIntegrationMode _integrationMode = TaskbarIntegrationMode.Disabled;
    private string _integrationStatusText = LocalizationManager.Get("Str_Widgets_TaskbarDisabled");

    private static System.Windows.Media.SolidColorBrush CreateHitTestBrush()
    {
        // 1/255 alpha is invisible while preventing clicks between glyphs from passing through to Shell_TrayWnd and covering the overlay.
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(1, 0, 0, 0));
        brush.Freeze();
        return brush;
    }

    public event EventHandler? StatusChanged;

    public TaskbarIntegrationMode IntegrationMode => _integrationMode;
    public string IntegrationStatusText => _integrationStatusText;

    public TaskbarMonitorWindow(AppState state)
    {
        _state = state;
        _settings = state.WidgetSettings.Normalize();
        DataContext = _state;
        InitializeComponent();

        _state.PropertyChanged += OnStatePropertyChanged;
        LocalizationManager.LanguageChanged += OnLanguageChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _geometryTimer.Tick += (_, _) => EvaluatePlacement();
        _zOrderTimer.Tick += (_, _) => EnsureAboveTaskbar();
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            RefreshTheme();
            EvaluatePlacement();
        };

        SourceInitialized += OnSourceInitialized;
        IsVisibleChanged += OnIsVisibleChanged;
        Closed += OnClosed;

        RootBorder.Background = HitTestTransparentBrush;
        ApplySettings(_settings);
    }

    public void SetEnabled(bool enabled)
    {
        if (_closed) return;
        _enabled = enabled;
        CancelRecovery();

        if (!enabled)
        {
            _geometryTimer.Stop();
            _zOrderTimer.Stop();
            _debounceTimer.Stop();
            UnregisterForegroundHook();
            _consecutiveGapMisses = 0;
            _lastPlacementPx = Rect.Empty;
            HideOverlay();
            UpdateStatus(TaskbarIntegrationMode.Disabled, LocalizationManager.Get("Str_Widgets_TaskbarDisabled"));
            return;
        }

        ApplySettings(_state.WidgetSettings);
        EnsureForegroundHook();
        EvaluatePlacement();
        if (!_geometryTimer.IsEnabled)
            _geometryTimer.Start();
        if (!_zOrderTimer.IsEnabled)
            _zOrderTimer.Start();
    }

    public void ApplySettings(WidgetSettingsData settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings.Normalize();

        WindowChrome.ApplyWidgetThemeResources(RootBorder, _settings.ThemeMode, 1.0, transparentTaskbar: true);
        RebuildMetrics();
        UpdateTooltip();

        if (_enabled)
        {
            if (IsVisible)
                SyncConsumerLease();
            EvaluatePlacement();
        }
    }

    public void RefreshTheme()
    {
        WindowChrome.ApplyWidgetThemeResources(RootBorder, _settings.ThemeMode, 1.0, transparentTaskbar: true);
        RebuildMetrics();
    }

    public void HandleTaskbarCreated()
    {
        if (_closed) return;

        AppLogger.Default.Info("TaskbarMonitor", "TaskbarCreated received; hiding overlay and scheduling bounded rediscovery.");
        _lastPlacementPx = Rect.Empty;
        HideOverlay();

        if (!_enabled)
            return;

        UpdateStatus(TaskbarIntegrationMode.HiddenFallbackToTray, LocalizationManager.Get("Str_Widgets_TaskbarRebuilding"));
        CancelRecovery();
        _recoveryCts = new CancellationTokenSource();
        _ = RunTaskbarRecoveryAsync(_recoveryCts.Token);
    }

    private async Task RunTaskbarRecoveryAsync(CancellationToken token)
    {
        int[] retryDelaysMs = [600, 1500, 3000];
        foreach (int delay in retryDelaysMs)
        {
            try
            {
                await Task.Delay(delay, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_closed || !_enabled || token.IsCancellationRequested)
                return;

            bool shown = false;
            Dispatcher.Invoke(() =>
            {
                if (_closed || !_enabled) return;
                RefreshTheme();
                EvaluatePlacement();
                shown = _integrationMode == TaskbarIntegrationMode.TaskbarAlignedOverlay;
            });

            if (shown)
            {
                AppLogger.Default.Info("TaskbarMonitor", "Recovered taskbar-aligned overlay after Explorer restart.");
                return;
            }
        }

        AppLogger.Default.Warning("TaskbarMonitor", "Could not re-establish safe taskbar gap after Explorer restart; staying on tray fallback.");
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _taskbarCreatedMessage = MonitorHelper.RegisterTaskbarCreatedMessage();
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
        MonitorHelper.ApplyOverlayStyles(_hwnd, clickThrough: false);
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible && _enabled)
        {
            SyncConsumerLease();
            RebuildMetrics();
            UpdateTooltip();
        }
        else
        {
            ReleaseConsumerLease();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        CancelRecovery();
        _geometryTimer.Stop();
        _zOrderTimer.Stop();
        _debounceTimer.Stop();
        UnregisterForegroundHook();
        _state.PropertyChanged -= OnStatePropertyChanged;
        LocalizationManager.LanguageChanged -= OnLanguageChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _hwndSource?.RemoveHook(WndProc);
        ReleaseConsumerLease();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            RebuildMetrics();
            UpdateTooltip();
            if (_enabled)
                EvaluatePlacement();
            else
                UpdateStatus(TaskbarIntegrationMode.Disabled, LocalizationManager.Get("Str_Widgets_TaskbarDisabled"));
        });

    private void EnsureForegroundHook()
    {
        if (_foregroundHook != IntPtr.Zero || _closed)
            return;

        _foregroundHookDelegate = OnForegroundWindowChanged;
        _foregroundHook = MonitorHelper.RegisterForegroundHook(_foregroundHookDelegate);
    }

    private void UnregisterForegroundHook()
    {
        if (_foregroundHook != IntPtr.Zero)
        {
            MonitorHelper.UnregisterWinEventHook(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }
        _foregroundHookDelegate = null;
    }

    private void OnForegroundWindowChanged(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (_closed || !_enabled)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            if (_closed || !_enabled)
                return;

            // Clicking the taskbar or switching windows often elevates Shell_TrayWnd above our topmost overlay.
            if (IsVisible)
            {
                IntPtr taskbarMonitor = MonitorHelper.GetPrimaryTaskbarMonitorHandle();
                if (MonitorHelper.IsFullscreenAppActiveOnMonitor(taskbarMonitor))
                {
                    EvaluatePlacement();
                    return;
                }
                EnsureAboveTaskbar();
            }
            else if (_integrationMode == TaskbarIntegrationMode.HiddenFallbackToTray)
            {
                EvaluatePlacement();
            }
        });
    }

    private void EnsureAboveTaskbar()
    {
        if (_closed || !_enabled || !IsVisible || _hwnd == IntPtr.Zero)
            return;

        IntPtr taskbarHwnd = MonitorHelper.FindTaskbarWindow();
        if (taskbarHwnd != IntPtr.Zero && !MonitorHelper.IsWindowAbove(_hwnd, taskbarHwnd))
        {
            MonitorHelper.RaiseTopmostNoActivate(_hwnd);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == MonitorHelper.WmMouseActivate)
        {
            handled = true;
            return new IntPtr(MonitorHelper.MaNoActivate);
        }

        if (_taskbarCreatedMessage != 0 && msg == (int)_taskbarCreatedMessage)
        {
            Dispatcher.BeginInvoke(HandleTaskbarCreated);
        }
        else if (msg is MonitorHelper.WmDpiChanged or MonitorHelper.WmDisplayChange or MonitorHelper.WmSettingChange)
        {
            ScheduleDebouncedRefresh();
        }

        return IntPtr.Zero;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => ScheduleDebouncedRefresh();

    private void ScheduleDebouncedRefresh()
    {
        if (_closed || !_enabled) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed || !_enabled) return;
            _debounceTimer.Stop();
            _debounceTimer.Start();
        });
    }

    private void OnStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_enabled || !IsVisible)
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
                if (_closed || !_enabled || !IsVisible) return;
                RebuildMetrics();
                UpdateTooltip();
                EvaluatePlacement();
            });
        }
    }

    private void EvaluatePlacement()
    {
        if (_closed || !_enabled)
            return;

        RootBorder.Measure(new System.Windows.Size(double.PositiveInfinity, 44));
        int requestedWidthDip = Math.Max(48, (int)Math.Ceiling(RootBorder.DesiredSize.Width));
        int requestedHeightDip = Math.Clamp((int)Math.Ceiling(RootBorder.DesiredSize.Height), 26, 36);

        var (autoHide, safeGapFound, placementPx, dpi, statusDetail) =
            MonitorHelper.TryFindTaskbarPlacement(requestedWidthDip, requestedHeightDip);

        if (autoHide)
        {
            _consecutiveGapMisses = 0;
            _lastPlacementPx = Rect.Empty;
            HideOverlay();
            UpdateStatus(TaskbarIntegrationMode.HiddenFallbackToTray, statusDetail);
            return;
        }

        IntPtr taskbarMonitor = MonitorHelper.GetPrimaryTaskbarMonitorHandle();
        if (MonitorHelper.IsFullscreenAppActiveOnMonitor(taskbarMonitor))
        {
            _consecutiveGapMisses = 0;
            _lastPlacementPx = Rect.Empty;
            HideOverlay();
            UpdateStatus(TaskbarIntegrationMode.HiddenFallbackToTray, LocalizationManager.Get("Str_Widgets_TaskbarFullscreen"));
            return;
        }

        if (!safeGapFound || placementPx.IsEmpty)
        {
            // Tolerate a single transient Win11 taskbar layout glitch while already visible before falling back.
            if (IsVisible && !_lastPlacementPx.IsEmpty && ++_consecutiveGapMisses < 2)
            {
                EnsureAboveTaskbar();
                return;
            }

            _consecutiveGapMisses = 0;
            _lastPlacementPx = Rect.Empty;
            HideOverlay();
            UpdateStatus(TaskbarIntegrationMode.HiddenFallbackToTray, statusDetail);
            return;
        }

        _consecutiveGapMisses = 0;
        double scale = dpi / 96.0;
        SizeToContent = SizeToContent.Manual;
        Width = Math.Round(placementPx.Width / scale, 1);
        Height = Math.Round(placementPx.Height / scale, 1);

        if (_hwnd == IntPtr.Zero)
            _hwnd = new WindowInteropHelper(this).EnsureHandle();

        bool needsReposition = !IsVisible || _lastPlacementPx != placementPx;
        if (needsReposition)
        {
            _lastPlacementPx = placementPx;
            MonitorHelper.ApplyOverlayStyles(_hwnd, clickThrough: false);
            MonitorHelper.SetWindowPosNoActivate(
                _hwnd,
                (int)Math.Round(placementPx.Left),
                (int)Math.Round(placementPx.Top),
                (int)Math.Round(placementPx.Width),
                (int)Math.Round(placementPx.Height),
                topmost: true);

            if (!IsVisible)
            {
                ShowActivated = false;
                Show();
                MonitorHelper.SetWindowPosNoActivate(
                    _hwnd,
                    (int)Math.Round(placementPx.Left),
                    (int)Math.Round(placementPx.Top),
                    (int)Math.Round(placementPx.Width),
                    (int)Math.Round(placementPx.Height),
                    topmost: true);
            }
        }
        else
        {
            EnsureAboveTaskbar();
        }

        UpdateStatus(TaskbarIntegrationMode.TaskbarAlignedOverlay, statusDetail);
    }

    private void HideOverlay()
    {
        if (IsVisible)
            Hide();
        else if (_hwnd != IntPtr.Zero)
            MonitorHelper.HideWindowNoActivate(_hwnd);
        ReleaseConsumerLease();
    }

    private void UpdateStatus(TaskbarIntegrationMode mode, string detail)
    {
        if (_integrationMode == mode && string.Equals(_integrationStatusText, detail, StringComparison.Ordinal))
            return;

        _integrationMode = mode;
        _integrationStatusText = detail;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SyncConsumerLease()
    {
        WidgetMetricKind[] metrics = GetEffectiveMetrics();
        if (_consumerLease is not null && _activeLeaseMetrics.SequenceEqual(metrics))
            return;

        ReleaseConsumerLease();
        _activeLeaseMetrics = metrics;
        _consumerLease = _state.AcquireConsumer("TaskbarMonitor", metrics);
    }

    private void ReleaseConsumerLease()
    {
        _consumerLease?.Dispose();
        _consumerLease = null;
        _activeLeaseMetrics = [];
    }

    private void CancelRecovery()
    {
        _recoveryCts?.Cancel();
        _recoveryCts?.Dispose();
        _recoveryCts = null;
    }

    private WidgetMetricKind[] GetEffectiveMetrics() =>
        _settings.TaskbarMetrics.Count > 0
            ? _settings.TaskbarMetrics.ToArray()
            : [WidgetMetricKind.BatteryPercent, WidgetMetricKind.BatteryPower];

    private void RebuildMetrics()
    {
        MetricsPanel.Children.Clear();
        bool hasItem = false;

        foreach (WidgetMetricKind kind in GetEffectiveMetrics())
        {
            UIElement? item = BuildMetricItem(kind);
            if (item is null) continue;

            if (hasItem)
                MetricsPanel.Children.Add(CreateDivider());

            MetricsPanel.Children.Add(item);
            hasItem = true;
        }

        if (!hasItem)
            MetricsPanel.Children.Add(BuildMetricItem(WidgetMetricKind.BatteryPercent)!);
    }

    private UIElement? BuildMetricItem(WidgetMetricKind kind)
    {
        switch (kind)
        {
            case WidgetMetricKind.BatteryPercent:
            {
                var panel = new StackPanel
                {
                    Orientation = System.Windows.Controls.Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                System.Windows.Media.Brush? dotBrush = ResolveStatusDotBrush();
                if (dotBrush is not null)
                {
                    panel.Children.Add(new Ellipse
                    {
                        Width = 5,
                        Height = 5,
                        Fill = dotBrush,
                        Margin = new Thickness(0, 0, 5, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
                panel.Children.Add(CreateText(_state.BatteryPercentText, 12, FontWeights.SemiBold, "PrimaryTextBrush"));
                return panel;
            }

            case WidgetMetricKind.BatteryPower:
                return CreateText(
                    _state.BatteryPowerCompactText,
                    11.5,
                    FontWeights.Normal,
                    _state.Charging ? "ChargingBrush" : "SecondaryTextBrush");

            case WidgetMetricKind.BatteryEta:
                if (string.IsNullOrWhiteSpace(_state.BatteryEtaText)) return null;
                return CreateText(_state.BatteryEtaText, 11, FontWeights.Normal, "SecondaryTextBrush");

            case WidgetMetricKind.CpuUsage:
                return CreateLabeledItem("CPU", _state.CpuText);

            case WidgetMetricKind.RamUsage:
                return CreateLabeledItem("RAM", FormatRamPercentText());

            case WidgetMetricKind.RefreshRate:
                return CreateText(_state.RefreshRate > 0 ? $"{_state.RefreshRate}Hz" : "--", 11.5, FontWeights.Normal, "SecondaryTextBrush");

            case WidgetMetricKind.ThermalMode:
                if (!_state.ThermalModeSupported) return null;
                return CreateText(FormatThermalShort(_state.ThermalMode), 11, FontWeights.Normal, "SecondaryTextBrush");

            default:
                return null;
        }
    }

    private StackPanel CreateLabeledItem(string label, string value)
    {
        var panel = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        var labelText = CreateText(label, 10.5, FontWeights.Normal, "TertiaryTextBrush");
        labelText.Margin = new Thickness(0, 0, 4, 0);
        panel.Children.Add(labelText);
        panel.Children.Add(CreateText(value, 11.5, FontWeights.Medium, "PrimaryTextBrush"));
        return panel;
    }

    private Border CreateDivider()
    {
        var divider = new Border
        {
            Width = 1,
            Height = 10,
            Margin = new Thickness(7, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        divider.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
        return divider;
    }

    private TextBlock CreateText(string text, double fontSize, FontWeight weight, string brushResourceKey)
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
        lines.Add(_integrationStatusText);
        lines.Add(LocalizationManager.Get("Str_Tooltip_TaskbarClick"));

        RootBorder.ToolTip = string.Join(Environment.NewLine, lines);
    }

    private void Root_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (RootBorder.TryFindResource("OverlayHoverBrush") is System.Windows.Media.Brush hover)
            RootBorder.Background = hover;
    }

    private void Root_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        RootBorder.Background = HitTestTransparentBrush;
    }

    private void Root_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (System.Windows.Application.Current is App app)
        {
            app.ToggleQuickPanel(MonitorHelper.GetWindowScreenRectDip(this));
            e.Handled = true;
        }
    }
}
