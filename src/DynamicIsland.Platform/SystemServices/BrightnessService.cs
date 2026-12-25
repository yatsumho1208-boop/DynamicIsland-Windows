using System.Management;
using System.Runtime.InteropServices;
using DynamicIsland.Core.Interfaces;
using DynamicIsland.Core.System;

namespace DynamicIsland.Platform.SystemServices;

public sealed class BrightnessService : IBrightnessService
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetMonitorBrightness(IntPtr hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetMonitorBrightness(IntPtr hMonitor, uint dwNewBrightness);

    private readonly object _lock = new();
    private CancellationTokenSource? _writeDebounceCts;
    private IntPtr _monitorHandle;
    private uint _ddcMin;
    private uint _ddcMax = 100;
    private bool _disposed;

    public BrightnessSnapshot Current { get; private set; } = BrightnessSnapshot.Unsupported("Probing…");
    public event EventHandler<BrightnessSnapshot>? BrightnessChanged;

    public void Initialize(IntPtr monitorHandle)
    {
        _monitorHandle = monitorHandle;
        _ = Task.Run(() =>
        {
            var probe = ProbeBrightness(monitorHandle);
            if (_disposed) return;
            Current = probe;
            BrightnessChanged?.Invoke(this, probe);
        });
    }

    public void SetBrightness(int percent)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        if (!Current.IsSupported)
            return;

        // Optimistically update UI immediately, debounce hardware write off the UI thread.
        Current = Current with { Level = clamped };
        BrightnessChanged?.Invoke(this, Current);

        CancellationTokenSource cts;
        CancellationToken token;
        lock (_lock)
        {
            var prev = _writeDebounceCts;
            cts = new CancellationTokenSource();
            token = cts.Token;
            _writeDebounceCts = cts;
            if (prev is not null)
            {
                try { prev.Cancel(); } catch { }
            }
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(75, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _disposed) return;

                if (Current.Source == BrightnessSource.Wmi)
                {
                    SetWmiBrightness(clamped);
                }
                else if (Current.Source == BrightnessSource.DdcCi)
                {
                    SetDdcBrightness(_monitorHandle, clamped);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                // Ignore transient hardware write failure.
            }
            finally
            {
                cts.Dispose();
            }
        });
    }

    private BrightnessSnapshot ProbeBrightness(IntPtr hMonitor)
    {
        // 1. Try WMI internal panel brightness first (fast & standard on laptops).
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            using var results = searcher.Get();
            foreach (ManagementObject obj in results)
            {
                var level = Convert.ToInt32(obj["CurrentBrightness"]);
                return new BrightnessSnapshot(true, BrightnessSource.Wmi, Math.Clamp(level, 0, 100), "Internal Display (WMI)");
            }
        }
        catch
        {
            // Desktop or unsupported WMI brightness provider — fall through to DDC/CI.
        }

        // 2. Try DDC/CI for external monitors.
        if (hMonitor != IntPtr.Zero)
        {
            PHYSICAL_MONITOR[]? monitors = null;
            try
            {
                if (GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out var count) && count > 0)
                {
                    monitors = new PHYSICAL_MONITOR[count];
                    if (GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
                    {
                        var phys = monitors[0].hPhysicalMonitor;
                        if (GetMonitorBrightness(phys, out var min, out var cur, out var max) && max > min)
                        {
                            _ddcMin = min;
                            _ddcMax = max;
                            var pct = (int)Math.Round(((double)(cur - min) / (max - min)) * 100.0);
                            var name = string.IsNullOrWhiteSpace(monitors[0].szPhysicalMonitorDescription)
                                ? "External Monitor (DDC/CI)"
                                : $"{monitors[0].szPhysicalMonitorDescription} (DDC/CI)";
                            return new BrightnessSnapshot(true, BrightnessSource.DdcCi, Math.Clamp(pct, 0, 100), name);
                        }
                    }
                }
            }
            catch
            {
                // DDC/CI unavailable.
            }
            finally
            {
                if (monitors is not null)
                    DestroyPhysicalMonitors((uint)monitors.Length, monitors);
            }
        }

        return BrightnessSnapshot.Unsupported("Display does not report WMI or DDC/CI brightness control");
    }

    private static void SetWmiBrightness(int percent)
    {
        using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM WmiMonitorBrightnessMethods");
        using var results = searcher.Get();
        foreach (ManagementObject obj in results)
        {
            obj.InvokeMethod("WmiSetBrightness", [1u, (byte)percent]);
            break;
        }
    }

    private void SetDdcBrightness(IntPtr hMonitor, int percent)
    {
        if (hMonitor == IntPtr.Zero) return;
        PHYSICAL_MONITOR[]? monitors = null;
        try
        {
            if (GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out var count) && count > 0)
            {
                monitors = new PHYSICAL_MONITOR[count];
                if (GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
                {
                    var target = _ddcMin + (uint)Math.Round((percent / 100.0) * (_ddcMax - _ddcMin));
                    SetMonitorBrightness(monitors[0].hPhysicalMonitor, target);
                }
            }
        }
        finally
        {
            if (monitors is not null)
                DestroyPhysicalMonitors((uint)monitors.Length, monitors);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        lock (_lock)
        {
            try { _writeDebounceCts?.Cancel(); } catch { }
            _writeDebounceCts = null;
        }
    }
}
