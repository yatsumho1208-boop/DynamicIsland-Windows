using System.Runtime.InteropServices;
using System.Text;
using DynamicIsland.Core.Interfaces;
using DynamicIsland.Core.System;

namespace DynamicIsland.Platform.Fullscreen;

public sealed class FullscreenDetector : IFullscreenDetector
{
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    private const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const int DWMWA_CLOAKED = 14;
    private const uint OBJID_WINDOW = 0;

    private enum QUERY_USER_NOTIFICATION_STATE
    {
        QUNS_NOT_PRESENT = 1,
        QUNS_BUSY = 2,
        QUNS_RUNNING_D3D_FULL_SCREEN = 3,
        QUNS_PRESENTATION_MODE = 4,
        QUNS_ACCEPTS_NOTIFICATIONS = 5,
        QUNS_QUIET_TIME = 6,
        QUNS_APP = 7
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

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
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE pquns);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow"
    };

    private IntPtr _ignoredHwnd;
    private Func<IntRect?>? _islandMonitorBoundsProvider;
    private Func<bool>? _checkAllMonitorsProvider;
    private IntPtr _hookFg;
    private IntPtr _hookMove;
    private IntPtr _hookLoc;
    private WinEventDelegate? _proc;

    public bool IsFullscreenActive { get; private set; }
    public event EventHandler<bool>? FullscreenChanged;

    public void Start(IntPtr ignoredWindowHandle, Func<IntRect?> islandMonitorBoundsProvider, Func<bool> checkAllMonitorsProvider)
    {
        _ignoredHwnd = ignoredWindowHandle;
        _islandMonitorBoundsProvider = islandMonitorBoundsProvider;
        _checkAllMonitorsProvider = checkAllMonitorsProvider;

        _proc = OnWinEvent;
        var flags = WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS;
        _hookFg = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, flags);
        _hookMove = SetWinEventHook(EVENT_SYSTEM_MOVESIZEEND, EVENT_SYSTEM_MOVESIZEEND, IntPtr.Zero, _proc, 0, 0, flags);
        _hookLoc = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _proc, 0, 0, flags);

        Reevaluate();
    }

    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (eventType == EVENT_OBJECT_LOCATIONCHANGE)
        {
            if (idObject != (int)OBJID_WINDOW || hwnd != GetForegroundWindow())
                return;
        }

        Reevaluate();
    }

    public void Reevaluate()
    {
        var fullscreen = DetectFullscreen();
        if (fullscreen != IsFullscreenActive)
        {
            IsFullscreenActive = fullscreen;
            FullscreenChanged?.Invoke(this, fullscreen);
        }
    }

    private bool DetectFullscreen()
    {
        try
        {
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == _ignoredHwnd)
                return false;

            if (!IsWindowVisible(fg) || IsIconic(fg))
                return false;

            if (DwmGetWindowAttribute(fg, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0)
                return false;

            var sb = new StringBuilder(64);
            GetClassName(fg, sb, sb.Capacity);
            var cls = sb.ToString();
            if (ShellClasses.Contains(cls))
                return false;

            // Check Windows notification state for D3D exclusive fullscreen / presentation mode.
            if (SHQueryUserNotificationState(out var qState) == 0)
            {
                if (qState is QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
                    or QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE)
                {
                    return true;
                }
            }

            if (!GetWindowRect(fg, out var wr))
                return false;

            var checkAll = _checkAllMonitorsProvider?.Invoke() ?? false;
            var hMon = MonitorFromWindow(fg, 2); // MONITOR_DEFAULTTONEAREST
            if (hMon == IntPtr.Zero) return false;

            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(hMon, ref mi)) return false;

            var mon = mi.rcMonitor;
            var coversMonitor =
                wr.Left <= mon.Left + 1 &&
                wr.Top <= mon.Top + 1 &&
                wr.Right >= mon.Right - 1 &&
                wr.Bottom >= mon.Bottom - 1;

            if (!coversMonitor)
                return false;

            if (checkAll)
                return true;

            var islandMon = _islandMonitorBoundsProvider?.Invoke();
            if (islandMon is null)
                return true;

            var m = islandMon.Value;
            return Math.Abs(mon.Left - m.Left) <= 2 &&
                   Math.Abs(mon.Top - m.Top) <= 2 &&
                   Math.Abs(mon.Right - m.Right) <= 2 &&
                   Math.Abs(mon.Bottom - m.Bottom) <= 2;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_hookFg != IntPtr.Zero) { UnhookWinEvent(_hookFg); _hookFg = IntPtr.Zero; }
        if (_hookMove != IntPtr.Zero) { UnhookWinEvent(_hookMove); _hookMove = IntPtr.Zero; }
        if (_hookLoc != IntPtr.Zero) { UnhookWinEvent(_hookLoc); _hookLoc = IntPtr.Zero; }
        _proc = null;
    }
}
