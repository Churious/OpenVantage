using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using OpenVantage.State;

namespace OpenVantage.UI;

public sealed record MonitorDescriptor(
    string DeviceName,
    string FriendlyName,
    Rect WorkAreaDip,
    Rect BoundsPx,
    Rect WorkAreaPx,
    uint Dpi,
    bool IsPrimary);

public static class MonitorHelper
{
    public const int WmMouseActivate = 0x0021;
    public const int MaNoActivate = 3;
    public const int WmDisplayChange = 0x007E;
    public const int WmDpiChanged = 0x02E0;
    public const int WmSettingChange = 0x001A;

    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExAppWindow = 0x00040000L;
    private const long WsExNoActivate = 0x08000000L;

    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly IntPtr HwndNoTopmost = new(-2);

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpNoOwnerZOrder = 0x0200;

    private const int SwHide = 0;
    private const int SwShowNoActivate = 4;

    private const uint MonitorDefaultToNearest = 2;
    private const uint MonitorDefaultToPrimary = 1;
    private const uint MonitorInfoPrimary = 1;
    private const int MdtEffectiveDpi = 0;

    private const uint AbmGetState = 0x00000004;
    private const uint AbmGetTaskbarPos = 0x00000005;
    private const uint AbsAutoHide = 0x00000001;
    private const uint AbeBottom = 3;

    private const int DwmwaExtendedFrameBounds = 9;
    private const int DwmwaCloaked = 14;
    private const uint GwHwndPrev = 3;
    private const uint EventSystemForeground = 0x0003;
    private const uint WineventOutOfContext = 0x0000;
    private const uint WineventSkipOwnProcess = 0x0002;

    public delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    private static readonly HashSet<string> TaskbarOccupiedClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Start",
        "ReBarWindow32",
        "MSTaskSwWClass",
        "MSTaskListWClass"
    };

    private static readonly HashSet<string> ShellDesktopClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "XamlExplorerHostIslandWindow",
        "Windows.UI.Core.CoreWindow"
    };

    public static IReadOnlyList<MonitorDescriptor> EnumerateMonitors()
    {
        var results = new List<MonitorDescriptor>();
        int index = 0;

        bool Callback(IntPtr hMonitor, IntPtr hdcMonitor, IntPtr lprcMonitor, IntPtr dwData)
        {
            var info = new MONITORINFOEXW { cbSize = Marshal.SizeOf<MONITORINFOEXW>() };
            if (!GetMonitorInfoW(hMonitor, ref info))
                return true;

            index++;
            uint dpi = GetMonitorDpi(hMonitor);
            double scale = dpi / 96.0;
            Rect boundsPx = ToRect(info.rcMonitor);
            Rect workPx = ToRect(info.rcWork);
            Rect workDip = new(
                workPx.Left / scale,
                workPx.Top / scale,
                workPx.Width / scale,
                workPx.Height / scale);

            bool isPrimary = (info.dwFlags & MonitorInfoPrimary) != 0;
            string device = info.szDevice ?? $"DISPLAY{index}";
            string primarySuffix = isPrimary ? " (주 모니터)" : "";
            string friendly = $"디스플레이 {index}{primarySuffix} · {(int)boundsPx.Width}×{(int)boundsPx.Height}";
            results.Add(new MonitorDescriptor(device, friendly, workDip, boundsPx, workPx, dpi, isPrimary));
            return true;
        }

        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, Callback, IntPtr.Zero);
        }
        catch
        {
            // Fall back below if monitor enumeration is unavailable.
        }

        if (results.Count == 0)
        {
            Rect fallback = SystemParameters.WorkArea;
            results.Add(new MonitorDescriptor("PRIMARY", "기본 디스플레이", fallback, fallback, fallback, 96, true));
        }

        return results;
    }

    public static (double Left, double Top) SnapToEdges(
        double left,
        double top,
        double width,
        double height,
        Rect workArea,
        double thresholdDip = 14)
    {
        double w = Math.Max(0, width);
        double h = Math.Max(0, height);
        double maxLeft = Math.Max(workArea.Left, workArea.Right - w);
        double maxTop = Math.Max(workArea.Top, workArea.Bottom - h);

        double snappedLeft = left;
        if (Math.Abs(left - workArea.Left) <= thresholdDip)
            snappedLeft = workArea.Left;
        else if (Math.Abs((left + w) - workArea.Right) <= thresholdDip)
            snappedLeft = maxLeft;

        double snappedTop = top;
        if (Math.Abs(top - workArea.Top) <= thresholdDip)
            snappedTop = workArea.Top;
        else if (Math.Abs((top + h) - workArea.Bottom) <= thresholdDip)
            snappedTop = maxTop;

        return (
            Math.Clamp(snappedLeft, workArea.Left, maxLeft),
            Math.Clamp(snappedTop, workArea.Top, maxTop));
    }

    public static (double Left, double Top) ComputeCornerPosition(
        OverlayCornerSnap corner,
        double width,
        double height,
        Rect workArea,
        double marginDip = 8)
    {
        double w = Math.Max(0, width);
        double h = Math.Max(0, height);
        double m = Math.Max(0, marginDip);
        double left = corner switch
        {
            OverlayCornerSnap.TopLeft or OverlayCornerSnap.BottomLeft => workArea.Left + m,
            OverlayCornerSnap.TopRight or OverlayCornerSnap.BottomRight => workArea.Right - w - m,
            _ => workArea.Right - w - m
        };
        double top = corner switch
        {
            OverlayCornerSnap.TopLeft or OverlayCornerSnap.TopRight => workArea.Top + m,
            OverlayCornerSnap.BottomLeft or OverlayCornerSnap.BottomRight => workArea.Bottom - h - m,
            _ => workArea.Bottom - h - m
        };

        return ClampToRect(left, top, w, h, workArea);
    }

    public static OverlayCornerSnap DetectCornerNear(
        double left,
        double top,
        double width,
        double height,
        Rect workArea,
        double thresholdDip = 24)
    {
        double w = Math.Max(0, width);
        double h = Math.Max(0, height);
        double distLeft = Math.Abs(left - workArea.Left);
        double distRight = Math.Abs((left + w) - workArea.Right);
        double distTop = Math.Abs(top - workArea.Top);
        double distBottom = Math.Abs((top + h) - workArea.Bottom);

        bool nearLeft = distLeft <= thresholdDip;
        bool nearRight = distRight <= thresholdDip;
        bool nearTop = distTop <= thresholdDip;
        bool nearBottom = distBottom <= thresholdDip;

        if (!(nearLeft || nearRight) || !(nearTop || nearBottom))
            return OverlayCornerSnap.None;

        bool chooseLeft = nearLeft && (!nearRight || distLeft <= distRight);
        bool chooseTop = nearTop && (!nearBottom || distTop <= distBottom);

        return (chooseLeft, chooseTop) switch
        {
            (true, true) => OverlayCornerSnap.TopLeft,
            (false, true) => OverlayCornerSnap.TopRight,
            (true, false) => OverlayCornerSnap.BottomLeft,
            (false, false) => OverlayCornerSnap.BottomRight
        };
    }

    public static MonitorDescriptor ResolveTargetMonitor(
        double? savedLeft,
        double? savedTop,
        double width,
        double height,
        IReadOnlyList<MonitorDescriptor> monitors,
        string preferredDevice)
    {
        if (monitors is null || monitors.Count == 0)
        {
            Rect fallback = SystemParameters.WorkArea;
            return new MonitorDescriptor("PRIMARY", "기본 디스플레이", fallback, fallback, fallback, 96, true);
        }

        if (!string.IsNullOrWhiteSpace(preferredDevice))
        {
            MonitorDescriptor? preferred = monitors.FirstOrDefault(m =>
                string.Equals(m.DeviceName, preferredDevice, StringComparison.OrdinalIgnoreCase));
            if (preferred is not null)
                return preferred;
        }

        if (savedLeft is double sx && savedTop is double sy && double.IsFinite(sx) && double.IsFinite(sy))
        {
            MonitorDescriptor? best = FindBestIntersectingMonitor(new Rect(sx, sy, Math.Max(1, width), Math.Max(1, height)), monitors);
            if (best is not null)
                return best;
        }

        return monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    }

    public static (double Left, double Top, string MonitorDevice) RecoverBounds(
        double? savedLeft,
        double? savedTop,
        double width,
        double height,
        IReadOnlyList<MonitorDescriptor> monitors,
        string preferredDevice)
    {
        double w = Math.Max(1, width);
        double h = Math.Max(1, height);

        if (monitors is null || monitors.Count == 0)
        {
            Rect fallback = SystemParameters.WorkArea;
            double left = savedLeft is double sl && double.IsFinite(sl) ? sl : fallback.Right - w - 16;
            double top = savedTop is double st && double.IsFinite(st) ? st : fallback.Bottom - h - 16;
            (double cl, double ct) = ClampToRect(left, top, w, h, fallback);
            return (cl, ct, "PRIMARY");
        }

        MonitorDescriptor? preferred = !string.IsNullOrWhiteSpace(preferredDevice)
            ? monitors.FirstOrDefault(m => string.Equals(m.DeviceName, preferredDevice, StringComparison.OrdinalIgnoreCase))
            : null;
        MonitorDescriptor primary = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
        MonitorDescriptor target = preferred ?? primary;

        if (savedLeft is double sx && savedTop is double sy && double.IsFinite(sx) && double.IsFinite(sy))
        {
            Rect savedRect = new(sx, sy, w, h);

            if (preferred is not null && savedRect.IntersectsWith(preferred.WorkAreaDip))
            {
                (double cl, double ct) = ClampToRect(sx, sy, w, h, preferred.WorkAreaDip);
                return (cl, ct, preferred.DeviceName);
            }

            if (preferred is null)
            {
                MonitorDescriptor? best = FindBestIntersectingMonitor(savedRect, monitors);
                if (best is not null)
                {
                    (double cl, double ct) = ClampToRect(sx, sy, w, h, best.WorkAreaDip);
                    return (cl, ct, best.DeviceName);
                }
            }
        }

        double defaultLeft = target.WorkAreaDip.Right - w - 16;
        double defaultTop = target.WorkAreaDip.Bottom - h - 16;
        (double recoveredLeft, double recoveredTop) = ClampToRect(defaultLeft, defaultTop, w, h, target.WorkAreaDip);
        return (recoveredLeft, recoveredTop, target.DeviceName);
    }

    public static (double Left, double Top) ComputeAnchorPopupPosition(
        Rect anchorDip,
        double popupWidth,
        double popupHeight,
        Rect workAreaDip,
        double gapDip = 8)
    {
        double w = Math.Max(1, popupWidth);
        double h = Math.Max(1, popupHeight);
        double maxLeft = Math.Max(workAreaDip.Left, workAreaDip.Right - w);
        double maxTop = Math.Max(workAreaDip.Top, workAreaDip.Bottom - h);

        double preferredLeft = anchorDip.Left + (anchorDip.Width - w) * 0.5;
        double left = Math.Clamp(preferredLeft, workAreaDip.Left, maxLeft);

        double aboveTop = anchorDip.Top - h - gapDip;
        double belowTop = anchorDip.Bottom + gapDip;
        bool fitsAbove = aboveTop >= workAreaDip.Top;
        bool fitsBelow = belowTop + h <= workAreaDip.Bottom;

        double anchorCenterY = anchorDip.Top + anchorDip.Height * 0.5;
        double workCenterY = workAreaDip.Top + workAreaDip.Height * 0.5;
        bool preferBelow = anchorCenterY < workCenterY;

        double top;
        if (preferBelow)
        {
            if (fitsBelow)
                top = belowTop;
            else if (fitsAbove)
                top = aboveTop;
            else
                return PlaceBesideOrClamp(anchorDip, w, h, workAreaDip, gapDip);
        }
        else
        {
            if (fitsAbove)
                top = aboveTop;
            else if (fitsBelow)
                top = belowTop;
            else
                return PlaceBesideOrClamp(anchorDip, w, h, workAreaDip, gapDip);
        }

        return (
            Math.Clamp(left, workAreaDip.Left, maxLeft),
            Math.Clamp(top, workAreaDip.Top, maxTop));
    }

    public static Rect? ComputeTaskbarGapPx(
        Rect taskbarPx,
        Rect monitorPx,
        Rect trayNotifyPx,
        IReadOnlyList<Rect> occupiedButtonsPx,
        int requestedWidthPx,
        int requestedHeightPx,
        int marginPx)
    {
        if (requestedWidthPx <= 0 || requestedHeightPx <= 0 || marginPx < 0)
            return null;
        if (taskbarPx.IsEmpty || monitorPx.IsEmpty || trayNotifyPx.IsEmpty)
            return null;
        if (occupiedButtonsPx is null || occupiedButtonsPx.Count == 0)
            return null;

        Rect t = Rect.Intersect(taskbarPx, monitorPx);
        if (t.IsEmpty || t.Width <= 0 || t.Height <= 0)
            return null;
        if (t.Width <= t.Height || requestedHeightPx > t.Height)
            return null;

        Rect n = Rect.Intersect(trayNotifyPx, t);
        if (n.IsEmpty || n.Width <= 0 || n.Height <= 0)
            return null;

        bool hasCredibleButton = false;
        double maxButtonRight = t.Left;
        foreach (Rect raw in occupiedButtonsPx)
        {
            if (raw.IsEmpty || raw.Width <= 0 || raw.Height <= 0)
                continue;
            // Reject oversized shell host surfaces such as CoreWindow (65535x67239) or full-bar bridges.
            if (raw.Width > monitorPx.Width || raw.Height > monitorPx.Height || raw.Width >= t.Width * 0.95)
                continue;

            Rect clipped = Rect.Intersect(raw, t);
            if (clipped.IsEmpty || clipped.Width <= 0 || clipped.Height <= 0)
                continue;
            if (clipped.Left >= n.Left)
                continue;

            hasCredibleButton = true;
            if (clipped.Right > maxButtonRight)
                maxButtonRight = clipped.Right;
        }

        if (!hasCredibleButton)
            return null;

        double gapLeft = Math.Max(t.Left, maxButtonRight) + marginPx;
        double gapRight = Math.Min(t.Right, n.Left) - marginPx;
        if (gapRight - gapLeft < requestedWidthPx)
            return null;

        double x = Math.Round(gapRight - requestedWidthPx);
        double y = Math.Round(t.Top + (t.Height - requestedHeightPx) * 0.5);

        if (x < gapLeft || x + requestedWidthPx > gapRight || y < t.Top || y + requestedHeightPx > t.Bottom)
            return null;

        return new Rect(x, y, requestedWidthPx, requestedHeightPx);
    }

    public static (bool AutoHide, bool SafeGapFound, Rect PlacementPx, uint Dpi, string StatusDetail) TryFindTaskbarPlacement(
        int requestedWidthDip,
        int requestedHeightDip)
    {
        if (requestedWidthDip <= 0 || requestedHeightDip <= 0)
            return (false, false, Rect.Empty, 96, "유효하지 않은 오버레이 크기 — 공식 트레이 아이콘 폴백");

        var stateData = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>() };
        ulong state = SHAppBarMessage(AbmGetState, ref stateData).ToUInt64();
        if ((state & AbsAutoHide) != 0)
            return (true, false, Rect.Empty, 96, "작업 표시줄 자동 숨김 활성 — 공식 트레이 아이콘 폴백");

        IntPtr taskbarHwnd = FindWindowW("Shell_TrayWnd", null);
        if (taskbarHwnd == IntPtr.Zero)
            return (false, false, Rect.Empty, 96, "작업 표시줄 창 미감지 — 공식 트레이 아이콘 폴백");

        uint dpi = GetWindowDpi(taskbarHwnd);
        var posData = new APPBARDATA
        {
            cbSize = (uint)Marshal.SizeOf<APPBARDATA>(),
            hWnd = taskbarHwnd
        };

        if (SHAppBarMessage(AbmGetTaskbarPos, ref posData) == UIntPtr.Zero)
            return (false, false, Rect.Empty, dpi, "작업 표시줄 위치 조회 실패 — 공식 트레이 아이콘 폴백");

        if (posData.uEdge != AbeBottom)
            return (false, false, Rect.Empty, dpi, "하단 작업 표시줄 외 위치 미지원 — 공식 트레이 아이콘 폴백");

        Rect taskbarPx = ToRect(posData.rc);
        if (taskbarPx.Width <= 0 || taskbarPx.Height <= 0)
        {
            if (!GetWindowRect(taskbarHwnd, out RECT fallbackRect))
                return (false, false, Rect.Empty, dpi, "작업 표시줄 영역 조회 실패 — 공식 트레이 아이콘 폴백");
            taskbarPx = ToRect(fallbackRect);
        }

        IntPtr monitorHandle = MonitorFromWindow(taskbarHwnd, MonitorDefaultToNearest);
        var monitorInfo = new MONITORINFOEXW { cbSize = Marshal.SizeOf<MONITORINFOEXW>() };
        if (monitorHandle == IntPtr.Zero || !GetMonitorInfoW(monitorHandle, ref monitorInfo))
            return (false, false, Rect.Empty, dpi, "모니터 정보 조회 실패 — 공식 트레이 아이콘 폴백");

        Rect monitorPx = ToRect(monitorInfo.rcMonitor);
        Rect trayNotifyPx = Rect.Empty;
        var occupiedButtons = new List<Rect>();
        var classNameBuffer = new StringBuilder(128);

        bool ChildCallback(IntPtr childHwnd, IntPtr lParam)
        {
            classNameBuffer.Clear();
            int len = GetClassNameW(childHwnd, classNameBuffer, classNameBuffer.Capacity);
            if (len <= 0) return true;
            string className = classNameBuffer.ToString();

            if (!GetWindowRect(childHwnd, out RECT childRect))
                return true;

            Rect rect = ToRect(childRect);
            if (rect.Width <= 0 || rect.Height <= 0 || rect.Width > monitorPx.Width || rect.Height > monitorPx.Height)
                return true;

            if (className.Equals("TrayNotifyWnd", StringComparison.OrdinalIgnoreCase))
            {
                trayNotifyPx = rect;
            }
            else if (TaskbarOccupiedClasses.Contains(className))
            {
                occupiedButtons.Add(rect);
            }
            return true;
        }

        EnumChildWindows(taskbarHwnd, ChildCallback, IntPtr.Zero);

        if (trayNotifyPx.IsEmpty)
            return (false, false, Rect.Empty, dpi, "알림 영역 경계 미확인 — 공식 트레이 아이콘 폴백");

        double scale = dpi / 96.0;
        int requestedWidthPx = (int)Math.Round(requestedWidthDip * scale);
        int requestedHeightPx = (int)Math.Round(requestedHeightDip * scale);
        int marginPx = (int)Math.Round(8 * scale);

        Rect? gap = ComputeTaskbarGapPx(taskbarPx, monitorPx, trayNotifyPx, occupiedButtons, requestedWidthPx, requestedHeightPx, marginPx);
        if (gap is not Rect placement)
            return (false, false, Rect.Empty, dpi, "안전 영역 미확보 — 공식 트레이 아이콘 폴백");

        return (false, true, placement, dpi, "작업 표시줄 정렬 오버레이 활성 (비인젝션)");
    }

    public static bool IsFullscreenAppActiveOnMonitor(IntPtr monitorHandle)
    {
        if (monitorHandle == IntPtr.Zero)
            monitorHandle = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MonitorDefaultToPrimary);
        if (monitorHandle == IntPtr.Zero)
            return false;

        IntPtr foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero || foreground == GetDesktopWindow() || foreground == GetShellWindow())
            return false;

        _ = GetWindowThreadProcessId(foreground, out uint pid);
        if (pid == (uint)Environment.ProcessId)
            return false;

        if (IsIconic(foreground))
            return false;

        if (DwmGetWindowAttributeInt(foreground, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        var classNameBuffer = new StringBuilder(128);
        if (GetClassNameW(foreground, classNameBuffer, classNameBuffer.Capacity) > 0 &&
            ShellDesktopClasses.Contains(classNameBuffer.ToString()))
            return false;

        IntPtr fgMonitor = MonitorFromWindow(foreground, MonitorDefaultToNearest);
        if (fgMonitor != monitorHandle)
            return false;

        RECT frameRect;
        if (DwmGetWindowAttributeRect(foreground, DwmwaExtendedFrameBounds, out frameRect, Marshal.SizeOf<RECT>()) != 0)
        {
            if (!GetWindowRect(foreground, out frameRect))
                return false;
        }

        var info = new MONITORINFOEXW { cbSize = Marshal.SizeOf<MONITORINFOEXW>() };
        if (!GetMonitorInfoW(monitorHandle, ref info))
            return false;

        uint dpi = GetMonitorDpi(monitorHandle);
        int tolerance = Math.Max(2, (int)Math.Round(4 * (dpi / 96.0)));
        RECT mon = info.rcMonitor;

        return frameRect.Left <= mon.Left + tolerance
            && frameRect.Top <= mon.Top + tolerance
            && frameRect.Right >= mon.Right - tolerance
            && frameRect.Bottom >= mon.Bottom - tolerance;
    }

    public static void ApplyOverlayStyles(IntPtr hwnd, bool clickThrough)
    {
        if (hwnd == IntPtr.Zero) return;
        long exStyle = GetWindowLongPtrCompat(hwnd, GwlExStyle).ToInt64();
        exStyle |= WsExToolWindow | WsExNoActivate;
        exStyle &= ~WsExAppWindow;
        if (clickThrough)
            exStyle |= WsExTransparent;
        else
            exStyle &= ~WsExTransparent;

        SetWindowLongPtrCompat(hwnd, GwlExStyle, new IntPtr(exStyle));
        _ = SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    public static void SetWindowPosNoActivate(IntPtr hwnd, int x, int y, int w, int h, bool topmost)
    {
        if (hwnd == IntPtr.Zero) return;
        _ = SetWindowPos(hwnd, topmost ? HwndTopmost : HwndNoTopmost, x, y, w, h, SwpNoActivate | SwpNoOwnerZOrder);
    }

    public static void RaiseTopmostNoActivate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        _ = SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
    }

    public static IntPtr FindTaskbarWindow() => FindWindowW("Shell_TrayWnd", null);

    public static bool IsWindowAbove(IntPtr windowHwnd, IntPtr referenceHwnd)
    {
        if (windowHwnd == IntPtr.Zero || referenceHwnd == IntPtr.Zero || windowHwnd == referenceHwnd)
            return true;

        // Walk upward (towards front of Z-order) from windowHwnd; if we encounter referenceHwnd,
        // then referenceHwnd (e.g. Shell_TrayWnd) is currently covering windowHwnd.
        IntPtr current = GetWindow(windowHwnd, GwHwndPrev);
        int guard = 0;
        while (current != IntPtr.Zero && guard++ < 512)
        {
            if (current == referenceHwnd)
                return false;
            current = GetWindow(current, GwHwndPrev);
        }
        return true;
    }

    public static IntPtr RegisterForegroundHook(WinEventDelegate callback) =>
        SetWinEventHook(
            EventSystemForeground,
            EventSystemForeground,
            IntPtr.Zero,
            callback,
            0,
            0,
            WineventOutOfContext | WineventSkipOwnProcess);

    public static void UnregisterWinEventHook(IntPtr hook)
    {
        if (hook != IntPtr.Zero)
            _ = UnhookWinEvent(hook);
    }

    public static void ShowWindowNoActivate(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
            _ = ShowWindow(hwnd, SwShowNoActivate);
    }

    public static void HideWindowNoActivate(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
            _ = ShowWindow(hwnd, SwHide);
    }

    public static uint RegisterTaskbarCreatedMessage() => RegisterWindowMessageW("TaskbarCreated");

    public static IntPtr GetMonitorHandleForWindow(IntPtr hwnd) =>
        hwnd != IntPtr.Zero
            ? MonitorFromWindow(hwnd, MonitorDefaultToNearest)
            : MonitorFromPoint(new POINT { X = 0, Y = 0 }, MonitorDefaultToPrimary);

    public static IntPtr GetPrimaryTaskbarMonitorHandle()
    {
        IntPtr taskbar = FindWindowW("Shell_TrayWnd", null);
        return GetMonitorHandleForWindow(taskbar);
    }

    public static uint GetWindowDpi(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
        {
            try
            {
                uint dpi = GetDpiForWindow(hwnd);
                if (dpi >= 72) return dpi;
            }
            catch
            {
                // Fall back to monitor DPI or 96.
            }
        }
        return GetMonitorDpi(GetMonitorHandleForWindow(hwnd));
    }

    public static Rect GetWindowScreenRectDip(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out RECT rect))
        {
            double scale = GetWindowDpi(hwnd) / 96.0;
            Rect px = ToRect(rect);
            return new Rect(px.Left / scale, px.Top / scale, px.Width / scale, px.Height / scale);
        }

        double width = window.ActualWidth > 0 ? window.ActualWidth : (double.IsFinite(window.Width) ? window.Width : 100);
        double height = window.ActualHeight > 0 ? window.ActualHeight : (double.IsFinite(window.Height) ? window.Height : 32);
        return new Rect(double.IsFinite(window.Left) ? window.Left : 0, double.IsFinite(window.Top) ? window.Top : 0, width, height);
    }

    public static Rect GetTrayAnchorDip()
    {
        IntPtr taskbarHwnd = FindWindowW("Shell_TrayWnd", null);
        if (taskbarHwnd != IntPtr.Zero)
        {
            uint dpi = GetWindowDpi(taskbarHwnd);
            double scale = dpi / 96.0;
            IntPtr trayHwnd = FindWindowExW(taskbarHwnd, IntPtr.Zero, "TrayNotifyWnd", null);
            if (trayHwnd != IntPtr.Zero && GetWindowRect(trayHwnd, out RECT trayRect))
            {
                Rect px = ToRect(trayRect);
                if (px.Width > 0 && px.Height > 0)
                    return new Rect(px.Left / scale, px.Top / scale, px.Width / scale, px.Height / scale);
            }
        }

        Rect work = SystemParameters.WorkArea;
        return new Rect(work.Right - 48, work.Bottom, 48, 48);
    }

    public static MonitorDescriptor GetMonitorContainingRect(Rect rectDip, IReadOnlyList<MonitorDescriptor>? monitors = null)
    {
        var list = monitors ?? EnumerateMonitors();
        MonitorDescriptor? best = FindBestIntersectingMonitor(rectDip, list);
        if (best is not null) return best;

        System.Windows.Point center = new(rectDip.Left + rectDip.Width * 0.5, rectDip.Top + rectDip.Height * 0.5);
        return list
            .OrderBy(m => DistanceSquaredToRect(center, m.WorkAreaDip))
            .First();
    }

    private static MonitorDescriptor? FindBestIntersectingMonitor(Rect rectDip, IReadOnlyList<MonitorDescriptor> monitors)
    {
        MonitorDescriptor? best = null;
        double bestArea = 0;
        foreach (MonitorDescriptor monitor in monitors)
        {
            Rect inter = Rect.Intersect(rectDip, monitor.WorkAreaDip);
            if (!inter.IsEmpty && inter.Width > 0 && inter.Height > 0)
            {
                double area = inter.Width * inter.Height;
                if (area > bestArea)
                {
                    bestArea = area;
                    best = monitor;
                }
            }
        }
        return best;
    }

    private static double DistanceSquaredToRect(System.Windows.Point p, Rect r)
    {
        double dx = p.X < r.Left ? r.Left - p.X : (p.X > r.Right ? p.X - r.Right : 0);
        double dy = p.Y < r.Top ? r.Top - p.Y : (p.Y > r.Bottom ? p.Y - r.Bottom : 0);
        return dx * dx + dy * dy;
    }

    private static (double Left, double Top) PlaceBesideOrClamp(
        Rect anchorDip,
        double popupWidth,
        double popupHeight,
        Rect workAreaDip,
        double gapDip)
    {
        double maxLeft = Math.Max(workAreaDip.Left, workAreaDip.Right - popupWidth);
        double maxTop = Math.Max(workAreaDip.Top, workAreaDip.Bottom - popupHeight);
        double leftCandidate = anchorDip.Left - popupWidth - gapDip;
        double rightCandidate = anchorDip.Right + gapDip;

        double left = leftCandidate >= workAreaDip.Left
            ? leftCandidate
            : (rightCandidate + popupWidth <= workAreaDip.Right
                ? rightCandidate
                : Math.Clamp(anchorDip.Left + (anchorDip.Width - popupWidth) * 0.5, workAreaDip.Left, maxLeft));

        double top = Math.Clamp(anchorDip.Top, workAreaDip.Top, maxTop);
        return (Math.Clamp(left, workAreaDip.Left, maxLeft), top);
    }

    private static (double Left, double Top) ClampToRect(double left, double top, double width, double height, Rect bounds) =>
        (Math.Clamp(left, bounds.Left, Math.Max(bounds.Left, bounds.Right - width)),
         Math.Clamp(top, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - height)));

    private static uint GetMonitorDpi(IntPtr monitorHandle)
    {
        if (monitorHandle == IntPtr.Zero) return 96;
        try
        {
            int hr = GetDpiForMonitor(monitorHandle, MdtEffectiveDpi, out uint dpiX, out _);
            if (hr == 0 && dpiX >= 72) return dpiX;
        }
        catch
        {
            // Fallback to 96 DPI on systems without shcore GetDpiForMonitor.
        }
        return 96;
    }

    private static Rect ToRect(RECT r)
    {
        int w = r.Right - r.Left;
        int h = r.Bottom - r.Top;
        return w <= 0 || h <= 0 ? Rect.Empty : new Rect(r.Left, r.Top, w, h);
    }

    private static IntPtr GetWindowLongPtrCompat(IntPtr hwnd, int index) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, index) : new IntPtr(GetWindowLong32(hwnd, index));

    private static IntPtr SetWindowLongPtrCompat(IntPtr hwnd, int index, IntPtr newValue) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hwnd, index, newValue) : new IntPtr(SetWindowLong32(hwnd, index, newValue.ToInt32()));

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, IntPtr lprcMonitor, IntPtr dwData);
    private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEXW
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEXW lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("shell32.dll")]
    private static extern UIntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowExW(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetWindowAttributeInt(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetWindowAttributeRect(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);
}
