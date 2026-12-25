namespace DynamicIsland.Core.System;

public readonly record struct IntRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;

    public bool Contains(int x, int y) =>
        x >= Left && x < Right && y >= Top && y < Bottom;
}

public sealed record DisplayMonitorInfo(
    string Id,
    string DeviceName,
    string FriendlyName,
    bool IsPrimary,
    IntRect BoundsPx,
    IntRect WorkAreaPx,
    double DpiScale);

public sealed record BatterySnapshot(
    bool HasBattery,
    int Percent,
    bool IsCharging,
    bool IsPowerSaver,
    int? RemainingSeconds)
{
    public static BatterySnapshot Desktop { get; } = new(false, 100, false, false, null);
}

public enum BrightnessSource
{
    None,
    Wmi,
    DdcCi
}

public sealed record BrightnessSnapshot(
    bool IsSupported,
    BrightnessSource Source,
    int Level,
    string Details)
{
    public static BrightnessSnapshot Unsupported(string reason = "Not supported on this display") =>
        new(false, BrightnessSource.None, 0, reason);
}
