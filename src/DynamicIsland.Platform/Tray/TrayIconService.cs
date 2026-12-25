using System.Runtime.InteropServices;
using DynamicIsland.Platform.Windowing;

namespace DynamicIsland.Platform.Tray;

public sealed class TrayIconService : IDisposable
{
    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint cPlanes, uint cBitsPerPel, IntPtr lpvBits);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    private IntPtr _hwnd;
    private IntPtr _hIcon;
    private bool _added;
    private NativeWindowHelper? _windowHelper;

    public event Action? LeftClicked;
    public event Action? RightClicked;

    public void Initialize(NativeWindowHelper windowHelper, string tooltip = "Dynamic Island")
    {
        _windowHelper = windowHelper;
        _hwnd = windowHelper.Handle;
        _hIcon = CreatePillIcon();

        var data = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = NativeWindowHelper.WM_TRAYICON,
            hIcon = _hIcon,
            szTip = tooltip.Length > 127 ? tooltip[..127] : tooltip
        };

        _added = Shell_NotifyIcon(NIM_ADD, ref data);
        _windowHelper.TrayMessageReceived += OnTrayMessage;
    }

    public void UpdateTooltip(string tooltip)
    {
        if (!_added || _hwnd == IntPtr.Zero) return;
        var data = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_TIP,
            szTip = tooltip.Length > 127 ? tooltip[..127] : tooltip
        };
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private void OnTrayMessage(int lParamMsg)
    {
        switch (lParamMsg)
        {
            case WM_LBUTTONUP:
            case WM_LBUTTONDBLCLK:
                LeftClicked?.Invoke();
                break;
            case WM_RBUTTONUP:
            case WM_CONTEXTMENU:
                RightClicked?.Invoke();
                break;
        }
    }

    /// <summary>
    /// Generates a crisp 16x16 dark pill icon with subtle accent dot using pure Win32 GDI bitmaps (no System.Drawing dependency).
    /// </summary>
    private static IntPtr CreatePillIcon()
    {
        const int size = 16;
        var pixels = new uint[size * size];

        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                // Rounded horizontal pill centered in 16x16
                var cy = y - 7.5;
                var cx = Math.Clamp(x - 7.5, -3.5, 3.5) + 7.5;
                var dx = x - cx;
                var dist = Math.Sqrt(dx * dx + cy * cy);

                if (dist <= 3.6)
                {
                    // Accent dot on right side
                    var dotDist = Math.Sqrt((x - 10.2) * (x - 10.2) + (y - 7.5) * (y - 7.5));
                    if (dotDist <= 1.55)
                        pixels[y * size + x] = 0xFF64B5F6; // BGRA soft blue
                    else if (dist >= 2.9)
                        pixels[y * size + x] = 0xFF4B5563; // subtle rim
                    else
                        pixels[y * size + x] = 0xFF0E1015; // dark pill body
                }
                else
                {
                    pixels[y * size + x] = 0x00000000;
                }
            }
        }

        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        IntPtr hColor = IntPtr.Zero;
        IntPtr hMask = IntPtr.Zero;
        try
        {
            hColor = CreateBitmap(size, size, 1, 32, handle.AddrOfPinnedObject());
            var maskBytes = new byte[size * 2]; // all zeros = use alpha channel
            var maskHandle = GCHandle.Alloc(maskBytes, GCHandleType.Pinned);
            try
            {
                hMask = CreateBitmap(size, size, 1, 1, maskHandle.AddrOfPinnedObject());
            }
            finally
            {
                maskHandle.Free();
            }

            var info = new ICONINFO
            {
                fIcon = true,
                xHotspot = 0,
                yHotspot = 0,
                hbmMask = hMask,
                hbmColor = hColor
            };
            return CreateIconIndirect(ref info);
        }
        finally
        {
            handle.Free();
            if (hColor != IntPtr.Zero) DeleteObject(hColor);
            if (hMask != IntPtr.Zero) DeleteObject(hMask);
        }
    }

    public void Dispose()
    {
        if (_windowHelper is not null)
        {
            _windowHelper.TrayMessageReceived -= OnTrayMessage;
            _windowHelper = null;
        }

        if (_added && _hwnd != IntPtr.Zero)
        {
            var data = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = 1
            };
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }

        if (_hIcon != IntPtr.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
    }
}
