using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;

namespace DynamicIsland.Platform.Media;

public enum LauncherKind
{
    StoreApp,
    Executable,
    Url
}

public sealed record MediaLauncherItem(
    string Id,
    string DisplayName,
    LauncherKind Kind,
    string Target,
    string Glyph,
    BitmapSource? Icon);

public sealed class AppLauncherService
{
    private readonly AppIdentityResolver _identityResolver;
    private List<MediaLauncherItem>? _cached;

    public AppLauncherService(AppIdentityResolver identityResolver)
    {
        _identityResolver = identityResolver;
    }

    public IReadOnlyList<MediaLauncherItem> GetAvailableLaunchers(bool forceRefresh = false)
    {
        if (_cached is not null && !forceRefresh)
            return _cached;

        var items = new List<MediaLauncherItem>();
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var progFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        // Spotify (Microsoft Store / WindowsApps alias or standalone desktop install)
        var spotifyStore = Path.Combine(localAppData, "Microsoft", "WindowsApps", "Spotify.exe");
        var spotifyDesktop = Path.Combine(appData, "Spotify", "Spotify.exe");
        if (File.Exists(spotifyStore))
        {
            var id = _identityResolver.Resolve("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", spotifyStore);
            items.Add(new MediaLauncherItem("spotify", "Spotify", LauncherKind.StoreApp, "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "♫", id.Icon));
        }
        else if (File.Exists(spotifyDesktop))
        {
            items.Add(new MediaLauncherItem("spotify", "Spotify", LauncherKind.Executable, spotifyDesktop, "♫", _identityResolver.ExtractIconFromPath(spotifyDesktop)));
        }

        // YouTube & YouTube Music (opens in default browser)
        var chromePath = Path.Combine(progFiles, "Google", "Chrome", "Application", "chrome.exe");
        var edgePath = Path.Combine(progFilesX86, "Microsoft", "Edge", "Application", "msedge.exe");
        var browserIcon = File.Exists(chromePath)
            ? _identityResolver.ExtractIconFromPath(chromePath)
            : (File.Exists(edgePath) ? _identityResolver.ExtractIconFromPath(edgePath) : null);

        items.Add(new MediaLauncherItem("youtube", "YouTube", LauncherKind.Url, "https://www.youtube.com", "▶", null));
        items.Add(new MediaLauncherItem("ytmusic", "YT Music", LauncherKind.Url, "https://music.youtube.com", "♪", null));

        // Windows 11 Media Player (UWP/Store)
        var zuneAumid = "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic";
        var zune = _identityResolver.Resolve(zuneAumid);
        if (zune.Icon is not null)
        {
            items.Add(new MediaLauncherItem("mediaplayer", "Media Player", LauncherKind.StoreApp, zuneAumid, "◉", zune.Icon));
        }

        // VLC Media Player
        var vlc64 = Path.Combine(progFiles, "VideoLAN", "VLC", "vlc.exe");
        var vlc32 = Path.Combine(progFilesX86, "VideoLAN", "VLC", "vlc.exe");
        var vlcPath = File.Exists(vlc64) ? vlc64 : (File.Exists(vlc32) ? vlc32 : null);
        if (vlcPath is not null)
        {
            items.Add(new MediaLauncherItem("vlc", "VLC", LauncherKind.Executable, vlcPath, "▲", _identityResolver.ExtractIconFromPath(vlcPath)));
        }

        // Browsers (only if installed — handy when user wants to jump to browser media)
        if (File.Exists(chromePath))
        {
            items.Add(new MediaLauncherItem("chrome", "Chrome", LauncherKind.Executable, chromePath, "●", _identityResolver.ExtractIconFromPath(chromePath)));
        }
        else if (File.Exists(edgePath))
        {
            items.Add(new MediaLauncherItem("edge", "Edge", LauncherKind.Executable, edgePath, "●", browserIcon));
        }

        // Apple Music / TIDAL if present
        var appleAumid = "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App";
        var apple = _identityResolver.Resolve(appleAumid);
        if (apple.Icon is not null)
        {
            items.Add(new MediaLauncherItem("applemusic", "Apple Music", LauncherKind.StoreApp, appleAumid, "♫", apple.Icon));
        }

        _cached = items;
        return items;
    }

    public bool Launch(MediaLauncherItem item)
    {
        try
        {
            ProcessStartInfo psi = item.Kind switch
            {
                LauncherKind.StoreApp => new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"shell:AppsFolder\\{item.Target}",
                    UseShellExecute = true
                },
                LauncherKind.Url => new ProcessStartInfo
                {
                    FileName = item.Target,
                    UseShellExecute = true
                },
                _ => new ProcessStartInfo
                {
                    FileName = item.Target,
                    UseShellExecute = true
                }
            };

            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
