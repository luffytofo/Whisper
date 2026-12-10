using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace Whisper.App;

public sealed record SelectionCapture(
    string Text,
    IntPtr TargetHwnd,
    Win32Interop.RECT AnchorRect,
    string? SavedClipboardText);

/// <summary>
/// Captures &amp; replaces selected text across Windows desktop apps (including WeChat PC) via
/// Win32 clipboard + <c>SendInput</c> (<c>Ctrl+C</c>/<c>Ctrl+V</c>), while marking copied
/// plaintexts &amp; transient ciphertexts so Windows Clipboard History (<c>Win+V</c>) ignores them.
/// </summary>
public static class SystemTextBridge
{
    private static readonly uint CfExcludeMonitor =
        Win32Interop.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint CfCanIncludeHistory =
        Win32Interop.RegisterClipboardFormat("CanIncludeInClipboardHistory");
    private static readonly uint CfCanUploadCloud =
        Win32Interop.RegisterClipboardFormat("CanUploadToCloudClipboard");

    public static async Task<SelectionCapture?> CaptureSelectionAsync(uint hotKeyModifiers, uint hotKeyVk)
    {
        IntPtr targetHwnd = Win32Interop.GetForegroundWindow();
        Win32Interop.RECT anchorRect = ComputeAnchorRect(targetHwnd);
        string? savedText = TryReadClipboardUnicodeText();
        uint beforeSeq = Win32Interop.GetClipboardSequenceNumber();

        await Task.Run(() =>
        {
            WaitForPhysicalModifiersRelease(hotKeyModifiers, hotKeyVk, maxWaitMs: 240);
            SendCtrlCombo(vkLetter: 0x43); // 'C'
        });

        string? copiedText = null;
        int elapsed = 0;
        const int maxPollMs = 320;
        while (elapsed < maxPollMs)
        {
            await Task.Delay(18);
            elapsed += 18;
            if (Win32Interop.GetClipboardSequenceNumber() != beforeSeq)
            {
                copiedText = TryReadClipboardUnicodeText();
                if (!string.IsNullOrEmpty(copiedText))
                    break;
            }
        }

        if (string.IsNullOrEmpty(copiedText))
        {
            RestoreClipboardText(savedText);
            return null;
        }

        return new SelectionCapture(copiedText, targetHwnd, anchorRect, savedText);
    }

    public static async Task ReplaceSelectionAsync(
        string replacement,
        IntPtr targetHwnd,
        string? savedClipboardText,
        uint hotKeyModifiers,
        uint hotKeyVk)
    {
        TryWritePrivateClipboardText(replacement);
        uint pastedSeq = Win32Interop.GetClipboardSequenceNumber();

        await Task.Run(() =>
        {
            if (targetHwnd != IntPtr.Zero && Win32Interop.GetForegroundWindow() != targetHwnd)
            {
                Win32Interop.SetForegroundWindow(targetHwnd);
                Thread.Sleep(25);
            }
            WaitForPhysicalModifiersRelease(hotKeyModifiers, hotKeyVk, maxWaitMs: 220);
            SendCtrlCombo(vkLetter: 0x56); // 'V'
            Thread.Sleep(280);
        });

        if (Win32Interop.GetClipboardSequenceNumber() == pastedSeq)
        {
            RestoreClipboardText(savedClipboardText);
        }
    }

    public static void RestoreClipboardText(string? savedText)
    {
        if (savedText is null)
        {
            ClearClipboardSafe();
            return;
        }
        TryWriteClipboardText(savedText, includePrivacyFlags: false);
    }

    public static void CopySensitiveText(string text, int autoClearSeconds = 30)
    {
        TryWritePrivateClipboardText(text);
        uint expectedSeq = Win32Interop.GetClipboardSequenceNumber();
        if (autoClearSeconds <= 0) return;

        var timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(autoClearSeconds)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (Win32Interop.GetClipboardSequenceNumber() == expectedSeq)
            {
                ClearClipboardSafe();
            }
        };
        timer.Start();
    }

    // MARK: - Anchor Computation (Physical Pixels)

    private static Win32Interop.RECT ComputeAnchorRect(IntPtr foregroundHwnd)
    {
        if (foregroundHwnd != IntPtr.Zero)
        {
            uint tid = Win32Interop.GetWindowThreadProcessId(foregroundHwnd, out _);
            if (tid != 0)
            {
                var info = new Win32Interop.GUITHREADINFO
                {
                    cbSize = Marshal.SizeOf<Win32Interop.GUITHREADINFO>()
                };
                if (Win32Interop.GetGUIThreadInfo(tid, ref info) && info.hwndCaret != IntPtr.Zero)
                {
                    var topLeft = new Win32Interop.POINT { X = info.rcCaret.Left, Y = info.rcCaret.Top };
                    var botRight = new Win32Interop.POINT { X = info.rcCaret.Right, Y = info.rcCaret.Bottom };
                    if (Win32Interop.ClientToScreen(info.hwndCaret, ref topLeft) &&
                        Win32Interop.ClientToScreen(info.hwndCaret, ref botRight))
                    {
                        int w = Math.Max(16, botRight.X - topLeft.X);
                        int h = Math.Max(18, botRight.Y - topLeft.Y);
                        if (h <= 280)
                        {
                            return new Win32Interop.RECT
                            {
                                Left = topLeft.X,
                                Top = topLeft.Y,
                                Right = topLeft.X + w,
                                Bottom = topLeft.Y + h
                            };
                        }
                    }
                }
            }
        }

        if (Win32Interop.GetCursorPos(out var pt))
        {
            return new Win32Interop.RECT
            {
                Left = pt.X - 16,
                Top = pt.Y - 24,
                Right = pt.X + 16,
                Bottom = pt.Y + 16
            };
        }

        return new Win32Interop.RECT { Left = 400, Top = 300, Right = 432, Bottom = 340 };
    }

    // MARK: - Synthetic Input & Modifier Release

    private static void WaitForPhysicalModifiersRelease(uint hotKeyMods, uint triggerVk, int maxWaitMs)
    {
        int waited = 0;
        while (waited < maxWaitMs)
        {
            bool held =
                (triggerVk > 0 && IsKeyDown((int)triggerVk)) ||
                ((hotKeyMods & Win32Interop.MOD_SHIFT) != 0 && IsKeyDown(Win32Interop.VK_SHIFT)) ||
                ((hotKeyMods & Win32Interop.MOD_ALT) != 0 && IsKeyDown(Win32Interop.VK_MENU)) ||
                ((hotKeyMods & Win32Interop.MOD_WIN) != 0 && (IsKeyDown(Win32Interop.VK_LWIN) || IsKeyDown(Win32Interop.VK_RWIN)));
            if (!held) break;
            Thread.Sleep(12);
            waited += 12;
        }

        // Send clean key-ups for modifiers that might confuse Ctrl+C/Ctrl+V
        var release = new List<Win32Interop.INPUT>(4);
        if (IsKeyDown(Win32Interop.VK_SHIFT)) release.Add(MakeKeyInput(Win32Interop.VK_SHIFT, keyUp: true));
        if (IsKeyDown(Win32Interop.VK_MENU)) release.Add(MakeKeyInput(Win32Interop.VK_MENU, keyUp: true));
        if (IsKeyDown(Win32Interop.VK_LWIN)) release.Add(MakeKeyInput(Win32Interop.VK_LWIN, keyUp: true));
        if (IsKeyDown(Win32Interop.VK_RWIN)) release.Add(MakeKeyInput(Win32Interop.VK_RWIN, keyUp: true));
        if (release.Count > 0)
        {
            Win32Interop.SendInput((uint)release.Count, release.ToArray(), Marshal.SizeOf<Win32Interop.INPUT>());
        }
        Thread.Sleep(14);
    }

    private static bool IsKeyDown(int vk) => (Win32Interop.GetAsyncKeyState(vk) & 0x8000) != 0;

    private static void SendCtrlCombo(ushort vkLetter)
    {
        var inputs = new[]
        {
            MakeKeyInput(Win32Interop.VK_CONTROL, keyUp: false),
            MakeKeyInput(vkLetter, keyUp: false),
            MakeKeyInput(vkLetter, keyUp: true),
            MakeKeyInput(Win32Interop.VK_CONTROL, keyUp: true)
        };
        Win32Interop.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32Interop.INPUT>());
    }

    private static Win32Interop.INPUT MakeKeyInput(ushort vk, bool keyUp) => new()
    {
        type = Win32Interop.INPUT_KEYBOARD,
        U = new Win32Interop.InputUnion
        {
            ki = new Win32Interop.KEYBDINPUT
            {
                wVk = vk,
                wScan = 0,
                dwFlags = keyUp ? Win32Interop.KEYEVENTF_KEYUP : 0,
                time = 0,
                dwExtraInfo = UIntPtr.Zero
            }
        }
    };

    // MARK: - Win32 Clipboard with Privacy History Suppression

    private static void TryWritePrivateClipboardText(string text) =>
        TryWriteClipboardText(text, includePrivacyFlags: true);

    private static void TryWriteClipboardText(string text, bool includePrivacyFlags)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (Win32Interop.OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    Win32Interop.EmptyClipboard();

                    byte[] utf16 = Encoding.Unicode.GetBytes(text + "\0");
                    SetClipboardHGlobal(Win32Interop.CF_UNICODETEXT, utf16);

                    if (includePrivacyFlags)
                    {
                        byte[] dwordZero = { 0, 0, 0, 0 };
                        if (CfExcludeMonitor != 0) SetClipboardHGlobal(CfExcludeMonitor, dwordZero);
                        if (CfCanIncludeHistory != 0) SetClipboardHGlobal(CfCanIncludeHistory, dwordZero);
                        if (CfCanUploadCloud != 0) SetClipboardHGlobal(CfCanUploadCloud, dwordZero);
                    }
                    return;
                }
                finally
                {
                    Win32Interop.CloseClipboard();
                }
            }
            Thread.Sleep(15);
        }
    }

    private static void SetClipboardHGlobal(uint format, byte[] bytes)
    {
        IntPtr hMem = Win32Interop.GlobalAlloc(Win32Interop.GMEM_MOVEABLE, (UIntPtr)bytes.Length);
        if (hMem == IntPtr.Zero) return;

        IntPtr locked = Win32Interop.GlobalLock(hMem);
        if (locked == IntPtr.Zero)
        {
            Win32Interop.GlobalFree(hMem);
            return;
        }

        try
        {
            Marshal.Copy(bytes, 0, locked, bytes.Length);
        }
        finally
        {
            Win32Interop.GlobalUnlock(hMem);
        }

        if (Win32Interop.SetClipboardData(format, hMem) == IntPtr.Zero)
        {
            Win32Interop.GlobalFree(hMem);
        }
    }

    private static string? TryReadClipboardUnicodeText()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (Win32Interop.OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    IntPtr hData = Win32Interop.GetClipboardData(Win32Interop.CF_UNICODETEXT);
                    if (hData == IntPtr.Zero) return null;
                    IntPtr locked = Win32Interop.GlobalLock(hData);
                    if (locked == IntPtr.Zero) return null;
                    try
                    {
                        return Marshal.PtrToStringUni(locked);
                    }
                    finally
                    {
                        Win32Interop.GlobalUnlock(hData);
                    }
                }
                finally
                {
                    Win32Interop.CloseClipboard();
                }
            }
            Thread.Sleep(15);
        }
        return null;
    }

    private static void ClearClipboardSafe()
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (Win32Interop.OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    Win32Interop.EmptyClipboard();
                    return;
                }
                finally
                {
                    Win32Interop.CloseClipboard();
                }
            }
            Thread.Sleep(15);
        }
    }
}
