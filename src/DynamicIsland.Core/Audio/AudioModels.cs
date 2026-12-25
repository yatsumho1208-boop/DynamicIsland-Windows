namespace DynamicIsland.Core.Audio;

public sealed record MasterVolumeState(
    double Level,
    bool IsMuted,
    string DeviceName,
    bool IsAvailable)
{
    public static MasterVolumeState Unavailable { get; } =
        new(0.0, false, "No audio device", false);
}

public sealed record AppAudioSession(
    string Key,
    string ProcessName,
    string DisplayName,
    double Volume,
    bool IsMuted,
    bool IsActive,
    IReadOnlyList<int> ProcessIds,
    string? ExecutablePath)
{
    public int Percent => (int)Math.Round(Math.Clamp(Volume, 0.0, 1.0) * 100.0);
}
