using System.Runtime.InteropServices;
using DynamicIsland.Core.Interfaces;
using DynamicIsland.Core.System;

namespace DynamicIsland.Platform.Windowing;

public sealed class MonitorService : IMonitorService
{
    private const int MDT_EFFECTIVE_DPI = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromRect(ref IntRect lprc, uint dwFlags);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    private const uint MONITORINFOF_PRIMARY = 1;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    public IReadOnlyList<DisplayMonitorInfo> GetMonitors()
    {
        var list = new List<DisplayMonitorInfo>();
        var index = 1;

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfo(hMon, ref mi))
                return true;

            double scale = 1.0;
            try
            {
                if (GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 && dpiX > 0)
                    scale = dpiX / 96.0;
            }
            catch
            {
                scale = 1.0;
            }

            var isPrimary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0;
            var device = mi.szDevice;
            var bounds = new IntRect(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom);
            var work = new IntRect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);
            var friendly = isPrimary
                ? $"Display {index} (Primary) — {bounds.Width}×{bounds.Height} @ {Math.Round(scale * 100)}%"
                : $"Display {index} — {bounds.Width}×{bounds.Height} @ {Math.Round(scale * 100)}%";

            list.Add(new DisplayMonitorInfo(device, device, friendly, isPrimary, bounds, work, scale));
            index++;
            return true;
        }, IntPtr.Zero);

        return list;
    }

    public DisplayMonitorInfo ResolveTargetMonitor(string targetMonitorId)
    {
        var monitors = GetMonitors();
        if (monitors.Count == 0)
        {
            var fallback = new IntRect(0, 0, 1920, 1080);
            return new DisplayMonitorInfo("primary", "primary", "Primary Display", true, fallback, fallback, 1.0);
        }

        if (!string.IsNullOrWhiteSpace(targetMonitorId) &&
            !string.Equals(targetMonitorId, "primary", StringComparison.OrdinalIgnoreCase))
        {
            var match = monitors.FirstOrDefault(m =>
                string.Equals(m.Id, targetMonitorId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(m.DeviceName, targetMonitorId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return match;
        }

        return monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    }

    public IntPtr GetMonitorHandle(DisplayMonitorInfo monitor)
    {
        var rect = monitor.BoundsPx;
        return MonitorFromRect(ref rect, MONITOR_DEFAULTTONEAREST);
    }
}
