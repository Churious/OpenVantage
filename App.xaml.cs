using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenVantage.Cli;
using OpenVantage.Hardware;
using OpenVantage.Localization;
using OpenVantage.State;
using OpenVantage.UI;
using Forms = System.Windows.Forms;

namespace OpenVantage;

public partial class App : System.Windows.Application
{
    private const string MutexName = "OpenVantage.21V0.Singleton";
    private const string OpenEventName = "OpenVantage.21V0.Open";

    private Mutex? _mutex;
    private EventWaitHandle? _openEvent;
    private RegisteredWaitHandle? _openWaitHandle;
    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _openMenu;
    private Forms.ToolStripMenuItem? _quickPanelMenu;
    private Forms.ToolStripMenuItem? _overlayMenu;
    private Forms.ToolStripMenuItem? _taskbarMonitorMenu;
    private Forms.ToolStripMenuItem? _disableClickThroughMenu;
    private Forms.ToolStripMenuItem? _quitMenu;
    private AppState? _state;
    private AutomationEngine? _automation;
    private FlyoutWindow? _flyout;
    private DesktopWidgetWindow? _widget;
    private TaskbarMonitorWindow? _taskbarMonitor;
    private IDisposable? _trayConsumer;
    private HwndSource? _messageWindow;
    private uint _taskbarCreatedMessage;
    private string _trayRenderKey = "";
    private bool _ownsMutex;
    private bool _quitting;
    private bool _applyingSettings;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        if (e.Args.Length > 0)
        {
            AttachConsole(0xFFFFFFFF);
            Console.SetIn(new StreamReader(Console.OpenStandardInput()));
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
            Shutdown(CommandLine.Run(e.Args));
            return;
        }

        _mutex = new Mutex(true, MutexName, out _ownsMutex);
        if (!_ownsMutex)
        {
            try
            {
                using var signal = EventWaitHandle.OpenExisting(OpenEventName);
                signal.Set();
            }
            catch (WaitHandleCannotBeOpenedException) { }
            Shutdown();
            return;
        }

        AppLogger.Default.Info("App", $"Starting OpenVantage (StartMinimized={StartupSettings.StartMinimized}).");

        WindowChrome.ApplyThemeBrushes(this);
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        _state = new AppState();
        LocalizationManager.Apply(_state.WidgetSettings.Language);
        LocalizationManager.LanguageChanged += OnLanguageChanged;
        _state.PropertyChanged += OnStatePropertyChanged;
        _state.SettingsStore.Changed += OnWidgetSettingsChanged;

        _automation = new AutomationEngine();
        _automation.ApplyFailed += (_, ex) =>
        {
            AppLogger.Default.Warning("Automation", "Automation apply failed.", ex);
            _state.ErrorMessage = LocalizationManager.Format("Str_Power_AutomationFailed", ex.Message);
        };

        _openEvent = new EventWaitHandle(false, EventResetMode.AutoReset, OpenEventName);
        _openWaitHandle = ThreadPool.RegisterWaitForSingleObject(
            _openEvent,
            (_, _) => Dispatcher.BeginInvoke(OpenMain),
            null,
            Timeout.Infinite,
            false);

        InitializeMessageHost();
        InitializeTray(_state.WidgetSettings);

        var main = new MainWindow(_state);
        MainWindow = main;

        ApplyWidgetSettings(_state.WidgetSettings);

        if (StartupSettings.StartMinimized)
        {
            AppLogger.Default.Info("App", "Starting minimized to system tray with user-enabled widgets only.");
            main.ShowInTaskbar = false;
            _ = _state.RefreshAsync(force: true);
        }
        else
        {
            main.Show();
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLogger.Default.Error("Dispatcher", "Unhandled UI thread exception.", e.Exception);
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        AppLogger.Default.Error(
            "AppDomain",
            $"Unhandled AppDomain exception (IsTerminating={e.IsTerminating}).",
            e.ExceptionObject as Exception);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLogger.Default.Error("TaskScheduler", "Unobserved task exception.", e.Exception);
        e.SetObserved();
    }

    private void InitializeMessageHost()
    {
        // Real top-level hidden HWND (not HWND_MESSAGE) so shell TaskbarCreated broadcasts are received reliably.
        _taskbarCreatedMessage = MonitorHelper.RegisterTaskbarCreatedMessage();
        var parameters = new HwndSourceParameters("OpenVantageShellHost")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0
        };
        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook(MessageHostWndProc);
    }

    private IntPtr MessageHostWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMessage != 0 && msg == (int)_taskbarCreatedMessage)
        {
            Dispatcher.BeginInvoke(HandleExplorerTaskbarCreated);
        }
        return IntPtr.Zero;
    }

    private void HandleExplorerTaskbarCreated()
    {
        if (_quitting) return;
        AppLogger.Default.Info("App", "TaskbarCreated received; recovering tray icon and taskbar monitor.");

        if (_tray is not null)
        {
            try
            {
                _tray.Visible = false;
                _trayRenderKey = "";
                _tray.Visible = true;
                UpdateTray();
            }
            catch (Exception ex)
            {
                AppLogger.Default.Warning("App", "Tray icon recovery failed.", ex);
            }
        }

        _taskbarMonitor?.HandleTaskbarCreated();
    }

    private void InitializeTray(WidgetSettingsData settings)
    {
        var menu = new Forms.ContextMenuStrip();
        _openMenu = new Forms.ToolStripMenuItem(LocalizationManager.Get("Str_Tray_OpenApp"), null, (_, _) => OpenMain());
        menu.Items.Add(_openMenu);
        _quickPanelMenu = new Forms.ToolStripMenuItem(LocalizationManager.Get("Str_Tray_QuickPanel"), null, (_, _) => ShowQuickPanel());
        menu.Items.Add(_quickPanelMenu);
        menu.Items.Add(new Forms.ToolStripSeparator());

        _overlayMenu = new Forms.ToolStripMenuItem(LocalizationManager.Get("Str_Tray_ShowOverlay"))
        {
            CheckOnClick = true,
            Checked = settings.DesktopOverlayEnabled
        };
        _overlayMenu.Click += (_, _) => SetWidgetVisible(_overlayMenu.Checked);
        menu.Items.Add(_overlayMenu);

        _taskbarMonitorMenu = new Forms.ToolStripMenuItem(LocalizationManager.Get("Str_Tray_ShowTaskbar"))
        {
            CheckOnClick = true,
            Checked = settings.TaskbarMonitorEnabled
        };
        _taskbarMonitorMenu.Click += (_, _) => SetTaskbarMonitorVisible(_taskbarMonitorMenu.Checked);
        menu.Items.Add(_taskbarMonitorMenu);

        _disableClickThroughMenu = new Forms.ToolStripMenuItem(LocalizationManager.Get("Str_Tray_DisableClickThrough"))
        {
            Visible = settings.OverlayClickThrough,
            Enabled = settings.OverlayClickThrough
        };
        _disableClickThroughMenu.Click += (_, _) => DisableOverlayClickThrough();
        menu.Items.Add(_disableClickThroughMenu);

        menu.Items.Add(new Forms.ToolStripSeparator());
        _quitMenu = new Forms.ToolStripMenuItem(LocalizationManager.Get("Str_Tray_Quit"), null, (_, _) => Quit());
        menu.Items.Add(_quitMenu);

        _tray = new Forms.NotifyIcon
        {
            Icon = CreateTrayIcon(),
            Text = "OpenVantage",
            Visible = true,
            ContextMenuStrip = menu
        };
        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
                ToggleQuickPanel(MonitorHelper.GetTrayAnchorDip());
        };
        _tray.DoubleClick += (_, _) => OpenMain();

        SyncTrayConsumer(settings.TrayIconShowsBatteryPercent);
        UpdateTray();
    }

    private void OnStatePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName is nameof(AppState.BatteryPercent)
            or nameof(AppState.PowerOnline)
            or nameof(AppState.Charging)
            or nameof(AppState.ConservationEnabled)
            or nameof(AppState.PowerMode)
            or nameof(AppState.RefreshRate)
            or nameof(AppState.HasLoadedOnce))
        {
            Dispatcher.BeginInvoke(UpdateTray);
        }
    }

    private void OnWidgetSettingsChanged(object? sender, WidgetSettingsData settings) =>
        Dispatcher.BeginInvoke(() => ApplyWidgetSettings(settings));

    private void ApplyWidgetSettings(WidgetSettingsData settings)
    {
        if (_state is null || _quitting || _applyingSettings)
            return;

        _applyingSettings = true;
        try
        {
            WidgetSettingsData normalized = settings.Normalize();
            LocalizationManager.Apply(normalized.Language);

            // Keep legacy StartupSettings keys synced for MainWindow compatibility until Wave 4.
            StartupSettings.DesktopWidgetEnabled = normalized.DesktopOverlayEnabled;
            StartupSettings.DesktopWidgetTopmost = normalized.OverlayTopmost;
            StartupSettings.TrayIconShowsBatteryPercent = normalized.TrayIconShowsBatteryPercent;

            if (_overlayMenu is not null) _overlayMenu.Checked = normalized.DesktopOverlayEnabled;
            if (_taskbarMonitorMenu is not null) _taskbarMonitorMenu.Checked = normalized.TaskbarMonitorEnabled;
            if (_disableClickThroughMenu is not null)
            {
                _disableClickThroughMenu.Visible = normalized.OverlayClickThrough;
                _disableClickThroughMenu.Enabled = normalized.OverlayClickThrough;
            }

            if (normalized.DesktopOverlayEnabled)
            {
                if (_widget is null)
                {
                    _widget = new DesktopWidgetWindow(_state);
                    AppLogger.Default.Info("App", "Initialized Desktop Overlay window.");
                }
                _widget.ApplySettings(normalized);
                _widget.SetOverlayEnabled(true);
            }
            else if (_widget is not null)
            {
                _widget.ApplySettings(normalized);
                _widget.SetOverlayEnabled(false);
            }

            if (normalized.TaskbarMonitorEnabled)
            {
                if (_taskbarMonitor is null)
                {
                    _taskbarMonitor = new TaskbarMonitorWindow(_state);
                    AppLogger.Default.Info("App", "Initialized Taskbar Monitor window.");
                }
                _taskbarMonitor.ApplySettings(normalized);
                _taskbarMonitor.SetEnabled(true);
            }
            else if (_taskbarMonitor is not null)
            {
                _taskbarMonitor.ApplySettings(normalized);
                _taskbarMonitor.SetEnabled(false);
            }

            SyncTrayConsumer(normalized.TrayIconShowsBatteryPercent);
            _trayRenderKey = "";
            UpdateTray();

            if (MainWindow is MainWindow main && main.IsLoaded)
                main.SyncWidgetSettings();
        }
        finally
        {
            _applyingSettings = false;
        }
    }

    private void SyncTrayConsumer(bool enabled)
    {
        if (_state is null) return;
        if (enabled)
        {
            _trayConsumer ??= _state.AcquireConsumer("Tray");
        }
        else
        {
            _trayConsumer?.Dispose();
            _trayConsumer = null;
        }
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color))
            return;

        Dispatcher.BeginInvoke(() =>
        {
            WindowChrome.ApplyThemeBrushes(this);
            if (MainWindow is MainWindow main) main.RefreshBackdrop();
            _flyout?.RefreshBackdrop();
            _widget?.RefreshBackdrop();
            _taskbarMonitor?.RefreshTheme();
            if (_tray is not null)
            {
                _trayRenderKey = "";
                UpdateTray();
            }
        });
    }

    private Icon CreateTrayIcon()
    {
        bool showPercent = _state?.WidgetSettings.TrayIconShowsBatteryPercent ?? StartupSettings.TrayIconShowsBatteryPercent;
        using var bitmap = RenderTrayIconBitmap(
            showPercent,
            _state?.BatteryPercent ?? 0,
            _state?.HasLoadedOnce == true,
            _state?.Charging == true,
            _state?.ConservationEnabled == true,
            WindowChrome.IsTaskbarDarkTheme());
        IntPtr handle = bitmap.GetHicon();
        try { return (Icon)Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }

    public static Bitmap RenderTrayIconBitmap(bool showPercent, double batteryPercent, bool hasLoadedOnce, bool charging, bool conservation, bool darkTaskbar)
    {
        Color stroke = darkTaskbar ? Color.White : Color.FromArgb(0x18, 0x18, 0x18);
        var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        using (var pen = new Pen(stroke, 2.4f))
        using (var brush = new SolidBrush(stroke))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            if (showPercent && hasLoadedOnce)
            {
                string text = Math.Clamp((int)Math.Round(batteryPercent), 0, 100).ToString();
                using var font = new System.Drawing.Font("Segoe UI", text.Length >= 3 ? 14f : 21f, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
                using var fmt = (StringFormat)StringFormat.GenericTypographic.Clone();
                fmt.Alignment = StringAlignment.Center;
                fmt.LineAlignment = StringAlignment.Center;
                fmt.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
                g.DrawString(text, font, brush, new RectangleF(0, 1, 32, 23), fmt);
                Color status = charging
                    ? (darkTaskbar ? Color.FromArgb(0x60, 0xCD, 0xFF) : Color.FromArgb(0x00, 0x67, 0xC0))
                    : conservation ? Color.FromArgb(0xD9, 0x77, 0x06) : stroke;
                using var accent = new SolidBrush(status);
                g.FillRectangle(accent, new Rectangle(2, 26, 28, 4));
            }
            else
            {
                g.DrawRoundedRectangle(pen, new Rectangle(7, 5, 18, 22), 3);
                g.FillRectangle(brush, 13, 2, 6, 3);
                g.FillRectangle(brush, 11, 10, 10, 2);
                g.FillRectangle(brush, 11, 15, 10, 2);
                g.FillRectangle(brush, 11, 20, 7, 2);
            }
        }
        return bitmap;
    }

    private void UpdateTray()
    {
        if (_tray is null || _state is null) return;
        bool showPercent = _state.WidgetSettings.TrayIconShowsBatteryPercent;
        string key = $"{showPercent}|{_state.BatteryPercent:F0}|{_state.Charging}|{_state.ConservationEnabled}|{WindowChrome.IsTaskbarDarkTheme()}|{_state.PowerMode}|{_state.RefreshRate}|{_state.HasLoadedOnce}";
        if (key != _trayRenderKey)
        {
            _trayRenderKey = key;
            var old = _tray.Icon;
            _tray.Icon = CreateTrayIcon();
            old?.Dispose();
        }
        string summary = !_state.HasLoadedOnce
            ? LocalizationManager.Get("Str_Tray_TooltipLoading")
            : LocalizationManager.Format(
                "Str_Tray_TooltipFormat",
                _state.BatteryPercent,
                _state.Charging
                    ? LocalizationManager.Get("Str_Battery_Charging")
                    : _state.PowerOnline
                        ? LocalizationManager.Get("Str_Battery_Idle")
                        : LocalizationManager.Get("Str_Battery_OnBattery"),
                LocalizationManager.Get(_state.ConservationEnabled ? "Str_On" : "Str_Off"),
                _state.RefreshRate);
        _tray.Text = WindowChrome.ClampTrayTooltip(summary);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_openMenu is not null) _openMenu.Text = LocalizationManager.Get("Str_Tray_OpenApp");
            if (_quickPanelMenu is not null) _quickPanelMenu.Text = LocalizationManager.Get("Str_Tray_QuickPanel");
            if (_overlayMenu is not null) _overlayMenu.Text = LocalizationManager.Get("Str_Tray_ShowOverlay");
            if (_taskbarMonitorMenu is not null) _taskbarMonitorMenu.Text = LocalizationManager.Get("Str_Tray_ShowTaskbar");
            if (_disableClickThroughMenu is not null) _disableClickThroughMenu.Text = LocalizationManager.Get("Str_Tray_DisableClickThrough");
            if (_quitMenu is not null) _quitMenu.Text = LocalizationManager.Get("Str_Tray_Quit");
            UpdateTray();
        });
    }

    internal void SetWidgetVisible(bool visible)
    {
        if (_state is null) return;
        SaveWidgetSettings(_state.WidgetSettings with { DesktopOverlayEnabled = visible });
    }

    internal void SetTaskbarMonitorVisible(bool visible)
    {
        if (_state is null) return;
        SaveWidgetSettings(_state.WidgetSettings with { TaskbarMonitorEnabled = visible });
    }

    internal void WidgetClosedByUser() => SetWidgetVisible(false);

    internal void SetWidgetTopmost(bool value)
    {
        if (_state is null) return;
        SaveWidgetSettings(_state.WidgetSettings with { OverlayTopmost = value });
    }

    internal void DisableOverlayClickThrough()
    {
        if (_state is null) return;
        AppLogger.Default.Info("App", "User disabled Desktop Overlay click-through from tray menu.");
        SaveWidgetSettings(_state.WidgetSettings with { OverlayClickThrough = false });
    }

    internal string GetTaskbarMonitorStatus() =>
        _taskbarMonitor?.IntegrationStatusText
        ?? (_state?.WidgetSettings.TaskbarMonitorEnabled == true
            ? LocalizationManager.Get("Str_Widgets_TaskbarInitializing")
            : LocalizationManager.Get("Str_Widgets_TaskbarDisabled"));

    internal void RefreshTray()
    {
        if (_state is not null && _state.WidgetSettings.TrayIconShowsBatteryPercent != StartupSettings.TrayIconShowsBatteryPercent)
        {
            SaveWidgetSettings(_state.WidgetSettings with { TrayIconShowsBatteryPercent = StartupSettings.TrayIconShowsBatteryPercent });
            return;
        }
        _trayRenderKey = "";
        UpdateTray();
    }

    internal void ShowQuickPanel(Rect? anchorDip = null)
    {
        if (_state is null) return;
        _flyout ??= new FlyoutWindow(_state);
        _flyout.ShowAnchoredTo(anchorDip ?? MonitorHelper.GetTrayAnchorDip());
    }

    internal void ToggleQuickPanel(Rect? anchorDip = null)
    {
        if (_state is null) return;
        _flyout ??= new FlyoutWindow(_state);
        if (_flyout.WasJustDismissedByDeactivate)
            return;
        if (_flyout.IsVisible && !_flyout.IsPinned)
        {
            _flyout.Hide();
        }
        else
        {
            _flyout.ShowAnchoredTo(anchorDip ?? MonitorHelper.GetTrayAnchorDip());
        }
    }

    private void SaveWidgetSettings(WidgetSettingsData updated)
    {
        if (_state is null) return;
        try
        {
            _state.SettingsStore.Save(updated);
        }
        catch (Exception ex)
        {
            AppLogger.Default.Warning("App", "Could not save widget settings.", ex);
            ApplyWidgetSettings(updated);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint processId);

    private void OpenMain()
    {
        if (MainWindow is not MainWindow window) return;
        window.ShowInTaskbar = true;
        window.Show();
        window.WindowState = WindowState.Normal;
        window.Topmost = true;
        window.Topmost = false;
        window.Activate();
    }

    internal void ShowMain() => OpenMain();

    internal void Quit()
    {
        _quitting = true;
        AppLogger.Default.Info("App", "Shutdown requested by user.");
        Shutdown();
    }

    internal bool IsQuitting => _quitting;

    protected override void OnExit(ExitEventArgs e)
    {
        AppLogger.Default.Info("App", "OpenVantage exiting cleanly.");

        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        LocalizationManager.LanguageChanged -= OnLanguageChanged;

        if (_state is not null)
        {
            _state.PropertyChanged -= OnStatePropertyChanged;
            _state.SettingsStore.Changed -= OnWidgetSettingsChanged;
        }

        _flyout?.Close();
        _widget?.Close();
        _taskbarMonitor?.Close();

        _trayConsumer?.Dispose();
        _trayConsumer = null;

        _messageWindow?.RemoveHook(MessageHostWndProc);
        _messageWindow?.Dispose();
        _messageWindow = null;

        _openWaitHandle?.Unregister(null);
        _openEvent?.Dispose();
        _automation?.Dispose();
        _state?.Dispose();

        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Icon?.Dispose();
            _tray.Dispose();
        }

        if (_ownsMutex) _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}

internal static class StartupSettings
{
    private const string Path = @"Software\OpenVantage";

    public static bool StartMinimized
    {
        get => Read("StartMinimized", 0) == 1;
        set => Write("StartMinimized", value ? 1 : 0);
    }

    public static bool StartWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            return key?.GetValue("OpenVantage") is not null;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (value && Environment.ProcessPath is { } exe) key.SetValue("OpenVantage", $"\"{exe}\"");
            else key.DeleteValue("OpenVantage", false);
        }
    }

    public static bool TrayIconShowsBatteryPercent { get => Read("TrayIconShowsBatteryPercent", 1) == 1; set => Write("TrayIconShowsBatteryPercent", value ? 1 : 0); }
    public static bool DesktopWidgetEnabled { get => Read("DesktopWidgetEnabled", 0) == 1; set => Write("DesktopWidgetEnabled", value ? 1 : 0); }
    public static bool DesktopWidgetTopmost { get => Read("DesktopWidgetTopmost", 0) == 1; set => Write("DesktopWidgetTopmost", value ? 1 : 0); }
    public static double? DesktopWidgetLeft { get => ReadDouble("DesktopWidgetLeft"); set => WriteDouble("DesktopWidgetLeft", value); }
    public static double? DesktopWidgetTop { get => ReadDouble("DesktopWidgetTop"); set => WriteDouble("DesktopWidgetTop", value); }

    private static int Read(string name, int fallback)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Path);
        return Convert.ToInt32(key?.GetValue(name, fallback) ?? fallback);
    }

    private static void Write(string name, int value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Path);
        key.SetValue(name, value, RegistryValueKind.DWord);
    }

    private static double? ReadDouble(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Path);
        return key?.GetValue(name) is object value && double.TryParse(value.ToString(), out var result) ? result : null;
    }

    private static void WriteDouble(string name, double? value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Path);
        if (value is double d) key.SetValue(name, d, RegistryValueKind.String);
        else key.DeleteValue(name, false);
    }
}

internal static class DrawingExtensions
{
    public static void DrawRoundedRectangle(this Graphics graphics, Pen pen, Rectangle bounds, int radius)
    {
        using var path = new GraphicsPath();
        int d = radius * 2;
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        graphics.DrawPath(pen, path);
    }
}
