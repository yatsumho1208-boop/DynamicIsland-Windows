using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace DynamicIsland.Platform.Media;

public sealed record ResolvedAppIdentity(string FriendlyName, BitmapSource? Icon);

public sealed class AppIdentityResolver
{
    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;
    private const int SIGDN_NORMALDISPLAY = 0;

    private static readonly Guid FOLDERID_AppsFolder = new("1e87508d-89c2-42f0-8a7e-645a0f50ca58");
    private static readonly Guid IID_IShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;
        public SIZE(int cx, int cy) { this.cx = cx; this.cy = cy; }
    }

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid bhid, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(int sigdnName, out IntPtr ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemInKnownFolder(
        [MarshalAs(UnmanagedType.LPStruct)] Guid kfid,
        uint dwKFFlags,
        string pszItem,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        out IntPtr ppv);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    private static readonly (string Pattern, string Name, string ProcessHint)[] KnownApps =
    [
        ("spotify", "Spotify", "Spotify"),
        ("chrome", "Google Chrome", "chrome"),
        ("msedge", "Microsoft Edge", "msedge"),
        ("edge", "Microsoft Edge", "msedge"),
        ("firefox", "Firefox", "firefox"),
        ("brave", "Brave", "brave"),
        ("opera", "Opera", "opera"),
        ("vivaldi", "Vivaldi", "vivaldi"),
        ("vlc", "VLC Media Player", "vlc"),
        ("applemusic", "Apple Music", "AppleMusic"),
        ("music", "Media Player", "Microsoft.Media.Player"),
        ("zune", "Media Player", "Music.UI"),
        ("tidal", "TIDAL", "TIDAL"),
        ("discord", "Discord", "Discord"),
        ("potplayer", "PotPlayer", "PotPlayerMini64"),
        ("wmplayer", "Windows Media Player", "wmplayer"),
        ("foobar", "foobar2000", "foobar2000"),
        ("mpv", "mpv", "mpv"),
        ("netflix", "Netflix", "msedge"),
        ("youtube", "YouTube", "chrome")
    ];

    private readonly object _cacheLock = new();
    private readonly Dictionary<string, ResolvedAppIdentity> _cache = new(StringComparer.OrdinalIgnoreCase);

    public ResolvedAppIdentity Resolve(string appUserModelId, string? fallbackProcessPath = null)
    {
        var cacheKey = !string.IsNullOrWhiteSpace(appUserModelId)
            ? appUserModelId
            : fallbackProcessPath ?? "unknown";

        lock (_cacheLock)
        {
            if (_cache.TryGetValue(cacheKey, out var cached))
                return cached;
        }

        string? friendlyName = null;
        BitmapSource? icon = null;

        // 1. Curated name match
        var matched = KnownApps.FirstOrDefault(k =>
            cacheKey.Contains(k.Pattern, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(matched.Name))
            friendlyName = matched.Name;

        // 2. Shell AppsFolder lookup (works great for UWP/MSIX and Start-menu desktop shortcuts)
        if (!string.IsNullOrWhiteSpace(appUserModelId))
        {
            try
            {
                if (SHCreateItemInKnownFolder(FOLDERID_AppsFolder, 0, appUserModelId, typeof(IShellItem).GUID, out var itemPtr) == 0 && itemPtr != IntPtr.Zero)
                {
                    var item = (IShellItem)Marshal.GetObjectForIUnknown(itemPtr);
                    try
                    {
                        if (string.IsNullOrWhiteSpace(friendlyName))
                        {
                            item.GetDisplayName(SIGDN_NORMALDISPLAY, out var namePtr);
                            if (namePtr != IntPtr.Zero)
                            {
                                try { friendlyName = Marshal.PtrToStringUni(namePtr); }
                                finally { Marshal.FreeCoTaskMem(namePtr); }
                            }
                        }

                        var factoryGuid = IID_IShellItemImageFactory;
                        if (Marshal.QueryInterface(itemPtr, in factoryGuid, out var factoryPtr) == 0 && factoryPtr != IntPtr.Zero)
                        {
                            var factory = (IShellItemImageFactory)Marshal.GetObjectForIUnknown(factoryPtr);
                            try
                            {
                                if (factory.GetImage(new SIZE(48, 48), 0x0, out var hBitmap) == 0 && hBitmap != IntPtr.Zero)
                                {
                                    try
                                    {
                                        var src = Imaging.CreateBitmapSourceFromHBitmap(
                                            hBitmap,
                                            IntPtr.Zero,
                                            Int32Rect.Empty,
                                            BitmapSizeOptions.FromEmptyOptions());
                                        src.Freeze();
                                        icon = src;
                                    }
                                    finally
                                    {
                                        DeleteObject(hBitmap);
                                    }
                                }
                            }
                            finally
                            {
                                Marshal.ReleaseComObject(factory);
                                Marshal.Release(factoryPtr);
                            }
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(item);
                        Marshal.Release(itemPtr);
                    }
                }
            }
            catch
            {
                // Ignore Shell lookup failures and try exe fallback.
            }
        }

        // 3. Executable icon fallback
        if (icon is null)
        {
            var exePath = fallbackProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) && !string.IsNullOrEmpty(matched.ProcessHint))
                exePath = TryFindRunningProcessPath(matched.ProcessHint);
            if (string.IsNullOrWhiteSpace(exePath) && !string.IsNullOrWhiteSpace(appUserModelId))
                exePath = TryFindRunningProcessPath(Path.GetFileNameWithoutExtension(appUserModelId));

            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
                icon = ExtractExeIcon(exePath);
        }

        // 4. Clean fallback name
        if (string.IsNullOrWhiteSpace(friendlyName))
        {
            friendlyName = CleanAumidName(appUserModelId, fallbackProcessPath);
        }

        var result = new ResolvedAppIdentity(friendlyName, icon);
        lock (_cacheLock)
        {
            if (_cache.Count > 128)
                _cache.Clear();
            _cache[cacheKey] = result;
        }
        return result;
    }

    public BitmapSource? ExtractIconFromPath(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            return null;

        lock (_cacheLock)
        {
            if (_cache.TryGetValue("exe:" + executablePath, out var cached))
                return cached.Icon;
        }

        var icon = ExtractExeIcon(executablePath);
        if (icon is not null)
        {
            lock (_cacheLock)
            {
                if (_cache.Count > 128)
                    _cache.Clear();
                _cache["exe:" + executablePath] = new ResolvedAppIdentity(Path.GetFileNameWithoutExtension(executablePath), icon);
            }
        }
        return icon;
    }

    private static BitmapSource? ExtractExeIcon(string path)
    {
        try
        {
            var info = new SHFILEINFO();
            var res = SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_ICON | SHGFI_LARGEICON);
            if (res == IntPtr.Zero || info.hIcon == IntPtr.Zero)
                return null;

            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(
                    info.hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(32, 32));
                src.Freeze();
                return src;
            }
            finally
            {
                DestroyIcon(info.hIcon);
            }
        }
        catch
        {
            return null;
        }
    }

    private static string? TryFindRunningProcessPath(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return null;
        try
        {
            var procs = Process.GetProcessesByName(processName);
            try
            {
                foreach (var p in procs)
                {
                    try
                    {
                        var path = p.MainModule?.FileName;
                        if (!string.IsNullOrWhiteSpace(path))
                            return path;
                    }
                    catch
                    {
                    }
                }
            }
            finally
            {
                foreach (var p in procs) p.Dispose();
            }
        }
        catch
        {
        }
        return null;
    }

    private static string CleanAumidName(string aumid, string? fallbackPath)
    {
        if (!string.IsNullOrWhiteSpace(fallbackPath))
        {
            var name = Path.GetFileNameWithoutExtension(fallbackPath);
            if (!string.IsNullOrWhiteSpace(name))
                return char.ToUpperInvariant(name[0]) + name[1..];
        }

        if (string.IsNullOrWhiteSpace(aumid))
            return "Media App";

        var cleaned = aumid;
        var bangIdx = cleaned.IndexOf('!');
        if (bangIdx > 0) cleaned = cleaned[..bangIdx];
        var usIdx = cleaned.IndexOf('_');
        if (usIdx > 0) cleaned = cleaned[..usIdx];
        cleaned = cleaned.Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
        var lastDot = cleaned.LastIndexOf('.');
        if (lastDot >= 0 && lastDot < cleaned.Length - 1)
            cleaned = cleaned[(lastDot + 1)..];

        return string.IsNullOrWhiteSpace(cleaned) ? "Media App" : cleaned;
    }
}
