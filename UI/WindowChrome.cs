using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using OpenVantage.State;
using MediaColor = System.Windows.Media.Color;

namespace OpenVantage.UI;

public static class WindowChrome
{
    public static string ClampTrayTooltip(string text) => text.Length <= 63 ? text : text[..63];

    public static (double Left, double Top) ClampWindowPosition(
        double left,
        double top,
        double width,
        double height,
        double workLeft,
        double workTop,
        double workRight,
        double workBottom) =>
        (Math.Clamp(left, workLeft, Math.Max(workLeft, workRight - width)),
         Math.Clamp(top, workTop, Math.Max(workTop, workBottom - height)));

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaSystemBackdropType = 38;

    private const int DwmwcpRound = 2;
    private const int DwmsbtMainWindow = 2;      // Windows 11 Mica
    private const int DwmsbtTransientWindow = 3; // Windows 11 Acrylic

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static bool IsSystemDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return Convert.ToInt32(key?.GetValue("AppsUseLightTheme", 1) ?? 1) == 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsTaskbarDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return Convert.ToInt32(key?.GetValue("SystemUsesLightTheme", 1) ?? 1) == 0;
        }
        catch
        {
            return true;
        }
    }

    public static bool ResolveDarkMode(WidgetThemeMode mode, bool forTaskbar = false) => mode switch
    {
        WidgetThemeMode.Dark => true,
        WidgetThemeMode.Light => false,
        _ => forTaskbar ? IsTaskbarDarkTheme() : IsSystemDarkTheme()
    };

    public static void ApplyBackdrop(Window window, bool isFlyout = false, WidgetThemeMode themeMode = WidgetThemeMode.System)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        int dark = ResolveDarkMode(themeMode) ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

        // Layered transparent windows draw their own rounded Fluent surface; never force DWM rounding or overwrite Background.
        if (window.AllowsTransparency)
        {
            window.Background = System.Windows.Media.Brushes.Transparent;
            return;
        }

        if (isFlyout)
        {
            int round = DwmwcpRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));
        }

        // Windows 11 22H2+ (Build 22621+) supports DWMWA_SYSTEMBACKDROP_TYPE natively.
        if (Environment.OSVersion.Version.Build >= 22621)
        {
            int backdrop = isFlyout ? DwmsbtTransientWindow : DwmsbtMainWindow;
            int hr = DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
            if (hr == 0)
            {
                window.Background = System.Windows.Media.Brushes.Transparent;
                return;
            }
        }

        window.SetResourceReference(Window.BackgroundProperty, "AppFallbackBackgroundBrush");
    }

    public static void ApplyWidgetThemeResources(
        FrameworkElement root,
        WidgetThemeMode mode,
        double opacity,
        bool transparentTaskbar = false)
    {
        ArgumentNullException.ThrowIfNull(root);

        bool dark = ResolveDarkMode(mode, forTaskbar: transparentTaskbar);
        double clampedOpacity = double.IsFinite(opacity) ? Math.Clamp(opacity, 0.0, 1.0) : 0.92;
        bool fullyTransparentBg = clampedOpacity <= 0.004;
        // 1/255 alpha is visually transparent while keeping Win32 layered-window hit-testing intact when click-through is off.
        byte surfaceAlpha = fullyTransparentBg ? (byte)1 : (byte)Math.Clamp(Math.Round(clampedOpacity * 255.0), 1, 255);
        byte darkBorderAlpha = fullyTransparentBg ? (byte)0 : (byte)Math.Clamp(Math.Round(0x28 * clampedOpacity), 0, 255);
        byte lightBorderAlpha = fullyTransparentBg ? (byte)0 : (byte)Math.Clamp(Math.Round(0x20 * clampedOpacity), 0, 255);

        MediaColor accent = GetSystemAccent();
        var res = root.Resources;

        if (dark)
        {
            if (transparentTaskbar)
            {
                res["OverlaySurfaceBrush"] = System.Windows.Media.Brushes.Transparent;
                res["OverlayBorderBrush"] = System.Windows.Media.Brushes.Transparent;
                SetBrush(res, "OverlayHoverBrush", MediaColor.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
            }
            else
            {
                SetBrush(res, "OverlaySurfaceBrush", MediaColor.FromArgb(surfaceAlpha, 0x20, 0x20, 0x20));
                if (darkBorderAlpha == 0)
                    res["OverlayBorderBrush"] = System.Windows.Media.Brushes.Transparent;
                else
                    SetBrush(res, "OverlayBorderBrush", MediaColor.FromArgb(darkBorderAlpha, 0xFF, 0xFF, 0xFF));
                SetBrush(res, "OverlayHoverBrush", MediaColor.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
            }

            SetBrush(res, "PrimaryTextBrush", MediaColor.FromRgb(0xFF, 0xFF, 0xFF));
            SetBrush(res, "SecondaryTextBrush", MediaColor.FromArgb(0xC8, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "TertiaryTextBrush", MediaColor.FromArgb(0x96, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "DividerBrush", MediaColor.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "ProgressTrackBrush", MediaColor.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "AccentBrush", LightenForDarkTheme(accent));
            SetBrush(res, "ChargingBrush", MediaColor.FromRgb(0x60, 0xCD, 0xFF));
            SetBrush(res, "ConservationBrush", MediaColor.FromRgb(0xF5, 0x9E, 0x0B));
            SetBrush(res, "StaleIndicatorBrush", MediaColor.FromRgb(0xFF, 0xB9, 0x00));
            SetBrush(res, "ErrorTextBrush", MediaColor.FromRgb(0xFF, 0x99, 0xA4));
        }
        else
        {
            if (transparentTaskbar)
            {
                res["OverlaySurfaceBrush"] = System.Windows.Media.Brushes.Transparent;
                res["OverlayBorderBrush"] = System.Windows.Media.Brushes.Transparent;
                SetBrush(res, "OverlayHoverBrush", MediaColor.FromArgb(0x14, 0x00, 0x00, 0x00));
            }
            else
            {
                SetBrush(res, "OverlaySurfaceBrush", MediaColor.FromArgb(surfaceAlpha, 0xFA, 0xFA, 0xFA));
                if (lightBorderAlpha == 0)
                    res["OverlayBorderBrush"] = System.Windows.Media.Brushes.Transparent;
                else
                    SetBrush(res, "OverlayBorderBrush", MediaColor.FromArgb(lightBorderAlpha, 0x00, 0x00, 0x00));
                SetBrush(res, "OverlayHoverBrush", MediaColor.FromArgb(0x0D, 0x00, 0x00, 0x00));
            }

            SetBrush(res, "PrimaryTextBrush", MediaColor.FromRgb(0x1A, 0x1A, 0x1A));
            SetBrush(res, "SecondaryTextBrush", MediaColor.FromArgb(0xAD, 0x00, 0x00, 0x00));
            SetBrush(res, "TertiaryTextBrush", MediaColor.FromArgb(0x7A, 0x00, 0x00, 0x00));
            SetBrush(res, "DividerBrush", MediaColor.FromArgb(0x22, 0x00, 0x00, 0x00));
            SetBrush(res, "ProgressTrackBrush", MediaColor.FromArgb(0x1C, 0x00, 0x00, 0x00));
            SetBrush(res, "AccentBrush", accent);
            SetBrush(res, "ChargingBrush", MediaColor.FromRgb(0x00, 0x67, 0xC0));
            SetBrush(res, "ConservationBrush", MediaColor.FromRgb(0xB4, 0x53, 0x09));
            SetBrush(res, "StaleIndicatorBrush", MediaColor.FromRgb(0x9D, 0x5D, 0x00));
            SetBrush(res, "ErrorTextBrush", MediaColor.FromRgb(0xC4, 0x2B, 0x1C));
        }
    }

    public static void ApplyThemeBrushes(System.Windows.Application app)
    {
        bool dark = IsSystemDarkTheme();
        var res = app.Resources;
        MediaColor accent = GetSystemAccent();

        if (dark)
        {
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
            SetBrush(res, "AccentBrush", LightenForDarkTheme(accent));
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

    private static MediaColor GetSystemAccent()
    {
        MediaColor accent = SystemParameters.WindowGlassColor;
        if (accent.A == 0) accent = MediaColor.FromRgb(0x00, 0x67, 0xC0);
        return accent;
    }

    private static MediaColor LightenForDarkTheme(MediaColor c)
    {
        // Ensure system accent color maintains Fluent 2 contrast on dark surfaces.
        byte r = (byte)Math.Min(255, c.R + (255 - c.R) * 0.35);
        byte g = (byte)Math.Min(255, c.G + (255 - c.G) * 0.35);
        byte b = (byte)Math.Min(255, c.B + (255 - c.B) * 0.35);
        return MediaColor.FromRgb(r, g, b);
    }

    private static void SetBrush(ResourceDictionary res, string key, MediaColor color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        res[key] = brush;
    }
}
