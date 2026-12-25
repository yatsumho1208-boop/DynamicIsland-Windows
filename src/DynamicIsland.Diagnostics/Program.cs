using DynamicIsland.Core.Media;
using DynamicIsland.Platform.Audio;
using DynamicIsland.Platform.Media;
using DynamicIsland.Platform.SystemServices;
using DynamicIsland.Platform.Windowing;

Console.WriteLine("=== Dynamic Island Diagnostics Probe ===");
Console.WriteLine($"OS: {Environment.OSVersion}");
Console.WriteLine($"Time: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
Console.WriteLine();

// 1. Monitors & DPI
var monitorService = new MonitorService();
var monitors = monitorService.GetMonitors();
Console.WriteLine($"[Monitors] Count: {monitors.Count}");
foreach (var m in monitors)
{
    Console.WriteLine($"  - {m.FriendlyName}");
    Console.WriteLine($"    BoundsPx: ({m.BoundsPx.Left},{m.BoundsPx.Top})..({m.BoundsPx.Right},{m.BoundsPx.Bottom})  WorkAreaPx: ({m.WorkAreaPx.Left},{m.WorkAreaPx.Top})..({m.WorkAreaPx.Right},{m.WorkAreaPx.Bottom})");
}
Console.WriteLine();

// 2. Battery
using var battery = new BatteryService();
battery.Refresh();
Console.WriteLine($"[Battery] HasBattery={battery.Current.HasBattery}, Percent={battery.Current.Percent}%, Charging={battery.Current.IsCharging}, PowerSaver={battery.Current.IsPowerSaver}");
Console.WriteLine();

// 3. Brightness
var primary = monitorService.ResolveTargetMonitor("primary");
using var brightness = new BrightnessService();
var brightnessDone = new TaskCompletionSource<bool>();
brightness.BrightnessChanged += (_, _) => brightnessDone.TrySetResult(true);
brightness.Initialize(monitorService.GetMonitorHandle(primary));
await Task.WhenAny(brightnessDone.Task, Task.Delay(2000));
Console.WriteLine($"[Brightness] Supported={brightness.Current.IsSupported}, Source={brightness.Current.Source}, Level={brightness.Current.Level}%, Details={brightness.Current.Details}");
Console.WriteLine();

// 4. WASAPI Audio
using var audio = new WasapiAudioService();
audio.Initialize();
Console.WriteLine($"[WASAPI Master] Available={audio.MasterVolume.IsAvailable}, Device=\"{audio.MasterVolume.DeviceName}\", Level={Math.Round(audio.MasterVolume.Level * 100)}%, Muted={audio.MasterVolume.IsMuted}");
Console.WriteLine($"[WASAPI App Sessions] Count: {audio.AppSessions.Count}");
foreach (var s in audio.AppSessions)
{
    Console.WriteLine($"  - {s.DisplayName} ({s.ProcessName}) | Active={s.IsActive} | Vol={s.Percent}% | Muted={s.IsMuted} | PIDs=[{string.Join(",", s.ProcessIds)}]");
}
Console.WriteLine();

// 5. GSMTC Media Sessions
var identity = new AppIdentityResolver();
using var media = new GsmtcMediaService(identity);
await media.InitializeAsync();
Console.WriteLine($"[GSMTC Sessions] Count: {media.CurrentSessions.Count}");
if (media.CurrentSessions.Count == 0)
{
    Console.WriteLine("  (No active GSMTC media sessions right now. Start Spotify/Chrome/Edge/WMP to inspect live capabilities.)");
}
foreach (var s in media.CurrentSessions)
{
    var tl = TimelineInterpolator.Compute(s.Timeline, s.Status, DateTimeOffset.UtcNow);
    Console.WriteLine($"  - App: {s.FriendlyAppName} (AUMID: {s.SourceAppUserModelId})");
    Console.WriteLine($"    Status={s.Status} | Kind={s.ContentKind} | SystemCurrent={s.IsSystemCurrent}");
    Console.WriteLine($"    Track: \"{s.DisplayTitle}\" — \"{s.DisplayArtist}\"");
    Console.WriteLine($"    Controls: Toggle={s.Capabilities.CanTogglePlayPause}, Play={s.Capabilities.CanPlay}, Pause={s.Capabilities.CanPause}, Prev={s.Capabilities.CanPrevious}, Next={s.Capabilities.CanNext}, Seek={s.Capabilities.CanSeek}");
    Console.WriteLine($"    Timeline: Supported={s.Timeline.IsSupported}, Elapsed={TimelineInterpolator.FormatTime(tl.Elapsed)}, Duration={TimelineInterpolator.FormatTime(tl.Duration)}");
    Console.WriteLine($"    Artwork: {(s.ArtworkKey is not null ? "Loaded" : "None")}, Accent={s.AccentColor?.ToHex() ?? "Default"}");
}

// Identify audio-only sessions (not exposed via GSMTC)
var audioOnly = audio.AppSessions
    .Where(a => a.IsActive && !media.CurrentSessions.Any(m =>
        m.SourceAppUserModelId.Contains(a.ProcessName, StringComparison.OrdinalIgnoreCase) ||
        m.FriendlyAppName.Contains(a.DisplayName, StringComparison.OrdinalIgnoreCase)))
    .ToList();

if (audioOnly.Count > 0)
{
    Console.WriteLine();
    Console.WriteLine($"[Audio-Only Active Apps (no GSMTC playback controls)] Count: {audioOnly.Count}");
    foreach (var a in audioOnly)
        Console.WriteLine($"  - {a.DisplayName} ({a.ProcessName}) — Vol={a.Percent}%, Muted={a.IsMuted}");
}

Console.WriteLine();
Console.WriteLine("=== Probe Complete ===");
