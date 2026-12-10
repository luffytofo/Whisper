using System.Text;
using System.Windows.Input;
using System.Windows.Interop;

namespace Whisper.App;

public sealed class GlobalHotKeyManager : IDisposable
{
    private const int HotKeyId = 0x5748; // 'WH'
    private HwndSource? _hwndSource;
    private Action? _callback;
    private bool _isRegistered;

    public bool Register(uint modifiers, uint vk, Action callback)
    {
        Unregister();
        EnsureWindow();

        _callback = callback;
        if (_hwndSource is null) return false;

        _isRegistered = Win32Interop.RegisterHotKey(
            _hwndSource.Handle,
            HotKeyId,
            modifiers | Win32Interop.MOD_NOREPEAT,
            vk);
        return _isRegistered;
    }

    public void Unregister()
    {
        if (_isRegistered && _hwndSource is not null)
        {
            Win32Interop.UnregisterHotKey(_hwndSource.Handle, HotKeyId);
            _isRegistered = false;
        }
    }

    public void Dispose()
    {
        Unregister();
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }

    private void EnsureWindow()
    {
        if (_hwndSource is not null) return;
        var parameters = new HwndSourceParameters("WhisperHotKeySink")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0,
            ExtendedWindowStyle = Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_NOACTIVATE
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Interop.WM_HOTKEY && (int)wParam.ToInt64() == HotKeyId)
        {
            handled = true;
            _callback?.Invoke();
        }
        return IntPtr.Zero;
    }

    public static string FormatHotKey(uint modifiers, uint vk)
    {
        var parts = new List<string>(4);
        if ((modifiers & Win32Interop.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((modifiers & Win32Interop.MOD_ALT) != 0) parts.Add("Alt");
        if ((modifiers & Win32Interop.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((modifiers & Win32Interop.MOD_WIN) != 0) parts.Add("Win");
        parts.Add(FormatVirtualKey(vk));
        return string.Join(" + ", parts);
    }

    public static string FormatVirtualKey(uint vk)
    {
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();
        if (vk is >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x7B) return $"F{vk - 0x6F}";
        return vk switch
        {
            0x20 => "Space",
            0x0D => "Enter",
            0x09 => "Tab",
            0x08 => "Backspace",
            0xC0 => "`",
            0xBD => "-",
            0xBB => "=",
            0xDB => "[",
            0xDD => "]",
            0xDC => "\\",
            0xBA => ";",
            0xDE => "'",
            0xBC => ",",
            0xBE => ".",
            0xBF => "/",
            _ => KeyInterop.KeyFromVirtualKey((int)vk).ToString()
        };
    }

    public static bool TryFromWpfModifiers(ModifierKeys mods, Key key, out uint winMods, out uint vk)
    {
        winMods = 0;
        vk = 0;

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System)
        {
            return false;
        }

        if ((mods & ModifierKeys.Control) != 0) winMods |= Win32Interop.MOD_CONTROL;
        if ((mods & ModifierKeys.Alt) != 0) winMods |= Win32Interop.MOD_ALT;
        if ((mods & ModifierKeys.Shift) != 0) winMods |= Win32Interop.MOD_SHIFT;
        if ((mods & ModifierKeys.Windows) != 0) winMods |= Win32Interop.MOD_WIN;

        if (winMods == 0) return false;

        int rawVk = KeyInterop.VirtualKeyFromKey(key);
        if (rawVk <= 0) return false;
        vk = (uint)rawVk;
        return true;
    }
}
