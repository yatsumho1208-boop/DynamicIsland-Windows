using System.Runtime.InteropServices;
using System.Windows.Interop;
using DynamicIsland.Core.System;

namespace DynamicIsland.Platform.Windowing;

public sealed class NativeWindowHelper : IDisposable
{
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_TOPMOST = 0x00000008;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    public const int WM_NCHITTEST = 0x0084;
    public const int WM_MOUSEACTIVATE = 0x0021;
    public const int WM_HOTKEY = 0x0312;
    public const int WM_DISPLAYCHANGE = 0x007E;
    public const int WM_DPICHANGED = 0x02E0;
    public const int WM_TRAYICON = 0x8000 + 42;

    public const int HTTRANSPARENT = -1;
    public const int HTCLIENT = 1;
    public const int MA_NOACTIVATE = 3;

    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public static readonly IntPtr HWND_TOPMOST = new(-1);

    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;
    private const int HOTKEY_ID = 0x51A0;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private HwndSource? _source;
    private Func<IntRect>? _hitRectProvider;
    private bool _hotkeyRegistered;

    public IntPtr Handle { get; private set; }

    public event Action? HotkeyPressed;
    public event Action? DisplayChanged;
    public event Action<int>? TrayMessageReceived;

    public void Attach(System.Windows.Window window, Func<IntRect> pillScreenHitRectProvider)
    {
        _hitRectProvider = pillScreenHitRectProvider;
        var helper = new WindowInteropHelper(window);
        Handle = helper.EnsureHandle();

        var exStyle = GetWindowLongPtr64(Handle, GWL_EXSTYLE).ToInt64();
        exStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
        SetWindowLongPtr64(Handle, GWL_EXSTYLE, new IntPtr(exStyle));

        _source = HwndSource.FromHwnd(Handle);
        _source?.AddHook(WndProc);
    }

    public void SetBoundsPx(int x, int y, int width, int height)
    {
        if (Handle == IntPtr.Zero) return;
        SetWindowPos(Handle, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE);
    }

    public void EnsureTopMost()
    {
        if (Handle == IntPtr.Zero) return;
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public bool RegisterToggleHotkey(string hotkeyText)
    {
        if (Handle == IntPtr.Zero) return false;
        UnregisterToggleHotkey();

        if (!TryParseHotkey(hotkeyText, out var mods, out var vk))
            return false;

        _hotkeyRegistered = RegisterHotKey(Handle, HOTKEY_ID, mods | MOD_NOREPEAT, vk);
        return _hotkeyRegistered;
    }

    public void UnregisterToggleHotkey()
    {
        if (_hotkeyRegistered && Handle != IntPtr.Zero)
        {
            UnregisterHotKey(Handle, HOTKEY_ID);
            _hotkeyRegistered = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                handled = true;
                return new IntPtr(MA_NOACTIVATE);

            case WM_NCHITTEST:
                if (_hitRectProvider is not null)
                {
                    var raw = lParam.ToInt64();
                    var screenX = unchecked((short)(raw & 0xFFFF));
                    var screenY = unchecked((short)((raw >> 16) & 0xFFFF));
                    var hitRect = _hitRectProvider();
                    if (!hitRect.Contains(screenX, screenY))
                    {
                        handled = true;
                        return new IntPtr(HTTRANSPARENT);
                    }
                }
                break;

            case WM_HOTKEY:
                if (wParam.ToInt32() == HOTKEY_ID)
                {
                    HotkeyPressed?.Invoke();
                    handled = true;
                }
                break;

            case WM_DISPLAYCHANGE:
            case WM_DPICHANGED:
                DisplayChanged?.Invoke();
                break;

            case WM_TRAYICON:
                TrayMessageReceived?.Invoke(unchecked((int)(lParam.ToInt64() & 0xFFFF)));
                handled = true;
                break;
        }

        return IntPtr.Zero;
    }

    private static bool TryParseHotkey(string text, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            switch (part.ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    modifiers |= MOD_CONTROL;
                    break;
                case "ALT":
                    modifiers |= MOD_ALT;
                    break;
                case "SHIFT":
                    modifiers |= MOD_SHIFT;
                    break;
                case "WIN":
                case "WINDOWS":
                    modifiers |= MOD_WIN;
                    break;
                default:
                    if (part.Length == 1 && char.IsLetterOrDigit(part[0]))
                    {
                        vk = char.ToUpperInvariant(part[0]);
                    }
                    else if (part.StartsWith('F') && int.TryParse(part[1..], out var fNum) && fNum is >= 1 and <= 12)
                    {
                        vk = (uint)(0x70 + (fNum - 1));
                    }
                    else
                    {
                        return false;
                    }
                    break;
            }
        }

        return modifiers != 0 && vk != 0;
    }

    public void Dispose()
    {
        UnregisterToggleHotkey();
        if (_source is not null)
        {
            _source.RemoveHook(WndProc);
            _source = null;
        }
    }
}
