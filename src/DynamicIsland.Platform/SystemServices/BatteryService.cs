using System.Runtime.InteropServices;
using DynamicIsland.Core.Interfaces;
using DynamicIsland.Core.System;
using Microsoft.Win32;

namespace DynamicIsland.Platform.SystemServices;

public sealed class BatteryService : IBatteryService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    private Timer? _timer;
    public BatterySnapshot Current { get; private set; } = BatterySnapshot.Desktop;
    public event EventHandler<BatterySnapshot>? BatteryChanged;

    public void Start()
    {
        Refresh();
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        if (Current.HasBattery)
        {
            _timer = new Timer(_ => Refresh(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        Refresh();
    }

    public void Refresh()
    {
        try
        {
            if (!GetSystemPowerStatus(out var status))
                return;

            var hasBattery = (status.BatteryFlag & 128) == 0 && status.BatteryLifePercent <= 100;
            var snapshot = hasBattery
                ? new BatterySnapshot(
                    HasBattery: true,
                    Percent: status.BatteryLifePercent,
                    IsCharging: status.ACLineStatus == 1,
                    IsPowerSaver: status.SystemStatusFlag == 1,
                    RemainingSeconds: status.BatteryLifeTime == uint.MaxValue ? null : (int)status.BatteryLifeTime)
                : BatterySnapshot.Desktop;

            if (snapshot != Current)
            {
                Current = snapshot;
                BatteryChanged?.Invoke(this, snapshot);
            }
        }
        catch
        {
            // Ignore transient power query failures.
        }
    }

    public void Dispose()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _timer?.Dispose();
        _timer = null;
    }
}
