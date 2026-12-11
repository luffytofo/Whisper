using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace Whisper.App;

public sealed record SelectionCapture(
    string Text,
    IntPtr TargetHwnd,
    Win32Interop.RECT CursorAnchorRect,
    Win32Interop.RECT? CaretAnchorRect,
    string? SavedClipboardText);

public sealed record SelectionCaptureResult(
    SelectionCapture? Capture,
    bool TargetMayBeElevated);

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

    public static async Task<SelectionCaptureResult> CaptureSelectionAsync(uint hotKeyModifiers, uint hotKeyVk)
    {
        IntPtr targetHwnd = Win32Interop.GetForegroundWindow();
        Win32Interop.RECT cursorAnchor = ComputeCursorAnchorRect();
        Win32Interop.RECT? caretAnchor = ComputeCaretAnchorRect(targetHwnd);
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
            bool elevated = Win32Interop.IsTargetProcessElevated(targetHwnd);
            return new SelectionCaptureResult(null, elevated);
        }

        return new SelectionCaptureResult(
            new SelectionCapture(copiedText, targetHwnd, cursorAnchor, caretAnchor, savedText),
            TargetMayBeElevated: false);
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

    /// <summary>
    /// Smooth 60fps in-place Unicode keystroke streaming session (<c>KEYEVENTF_UNICODE</c> / <c>VK_PACKET</c>),
    /// bypassing Chinese Pinyin IME composition and leaving the system clipboard untouched during replacement.
    /// </summary>
    public sealed class StreamingReplacementSession
    {
        private readonly object _lock = new();
        private readonly IntPtr _targetHwnd;
        private readonly string? _savedClipboardText;
        private readonly uint _hotKeyModifiers;
        private readonly uint _hotKeyVk;
        private readonly StringBuilder _pending = new();
        private readonly TaskCompletionSource<bool> _doneTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private bool _hasAnyEnqueued;
        private bool _producerFinished;
        private bool _workerRunning;
        private bool _preparedWindowAndMods;

        internal StreamingReplacementSession(
            IntPtr targetHwnd,
            string? savedClipboardText,
            uint hotKeyModifiers,
            uint hotKeyVk)
        {
            _targetHwnd = targetHwnd;
            _savedClipboardText = savedClipboardText;
            _hotKeyModifiers = hotKeyModifiers;
            _hotKeyVk = hotKeyVk;
        }

        public void AppendDelta(string delta)
        {
            if (string.IsNullOrEmpty(delta)) return;
            bool startWorker = false;
            lock (_lock)
            {
                _hasAnyEnqueued = true;
                _pending.Append(delta);
                if (!_workerRunning)
                {
                    _workerRunning = true;
                    startWorker = true;
                }
            }
            if (startWorker)
            {
                _ = Task.Run(DrainLoop);
            }
        }

        public async Task CompleteAsync(string finalText)
        {
            bool startWorker = false;
            lock (_lock)
            {
                if (!_hasAnyEnqueued && !string.IsNullOrEmpty(finalText))
                {
                    _hasAnyEnqueued = true;
                    _pending.Append(finalText);
                }
                _producerFinished = true;
                if (!_workerRunning)
                {
                    _workerRunning = true;
                    startWorker = true;
                }
            }
            if (startWorker)
            {
                _ = Task.Run(DrainLoop);
            }
            await _doneTcs.Task.ConfigureAwait(true);
            RestoreClipboardText(_savedClipboardText);
        }

        private void DrainLoop()
        {
            try
            {
                while (true)
                {
                    bool needPrep = false;
                    lock (_lock)
                    {
                        if (!_preparedWindowAndMods)
                        {
                            _preparedWindowAndMods = true;
                            needPrep = true;
                        }
                    }

                    if (needPrep)
                    {
                        if (_targetHwnd != IntPtr.Zero && Win32Interop.GetForegroundWindow() != _targetHwnd)
                        {
                            Win32Interop.SetForegroundWindow(_targetHwnd);
                            Thread.Sleep(20);
                        }
                        WaitForPhysicalModifiersRelease(_hotKeyModifiers, _hotKeyVk, maxWaitMs: 220);
                    }

                    string slice;
                    lock (_lock)
                    {
                        if (_pending.Length == 0)
                        {
                            _workerRunning = false;
                            if (_producerFinished)
                            {
                                _doneTcs.TrySetResult(true);
                            }
                            return;
                        }

                        int rem = _pending.Length;
                        int step = Math.Clamp((rem + 5) / 6, 4, 16);
                        if (step < rem && char.IsHighSurrogate(_pending[step - 1]))
                        {
                            step++;
                        }
                        slice = _pending.ToString(0, step);
                        _pending.Remove(0, step);
                    }

                    SendUnicodeSlice(slice.AsSpan());
                    Thread.Sleep(15);
                }
            }
            catch (Exception ex)
            {
                _doneTcs.TrySetException(ex);
            }
        }
    }

    public static StreamingReplacementSession BeginStreamingReplacement(
        IntPtr targetHwnd,
        string? savedClipboardText,
        uint hotKeyModifiers,
        uint hotKeyVk) =>
        new(targetHwnd, savedClipboardText, hotKeyModifiers, hotKeyVk);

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

    private static Win32Interop.RECT? ComputeCaretAnchorRect(IntPtr foregroundHwnd)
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
                    int caretH = info.rcCaret.Bottom - info.rcCaret.Top;
                    // Reject zeroed/uninitialized carets reported by non-editable chat bubble controls
                    if (caretH >= 8 && caretH <= 280 && (info.rcCaret.Left > 0 || info.rcCaret.Top > 0))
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
        }
        return null;
    }

    private static Win32Interop.RECT ComputeCursorAnchorRect()
    {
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
                ((hotKeyMods & Win32Interop.MOD_SHIFT) != 0 &&
                    (IsKeyDown(Win32Interop.VK_SHIFT) || IsKeyDown(Win32Interop.VK_LSHIFT) || IsKeyDown(Win32Interop.VK_RSHIFT))) ||
                ((hotKeyMods & Win32Interop.MOD_ALT) != 0 &&
                    (IsKeyDown(Win32Interop.VK_MENU) || IsKeyDown(Win32Interop.VK_LMENU) || IsKeyDown(Win32Interop.VK_RMENU))) ||
                ((hotKeyMods & Win32Interop.MOD_WIN) != 0 &&
                    (IsKeyDown(Win32Interop.VK_LWIN) || IsKeyDown(Win32Interop.VK_RWIN)));
            if (!held) break;
            Thread.Sleep(12);
            waited += 12;
        }

        // Send clean key-ups for any left/right modifiers still held so Ctrl+C / Ctrl+V aren't corrupted
        ushort[] checkKeys =
        {
            Win32Interop.VK_LSHIFT,
            Win32Interop.VK_RSHIFT,
            Win32Interop.VK_SHIFT,
            Win32Interop.VK_LMENU,
            Win32Interop.VK_RMENU,
            Win32Interop.VK_MENU,
            Win32Interop.VK_LWIN,
            Win32Interop.VK_RWIN
        };
        var release = new List<Win32Interop.INPUT>(8);
        foreach (ushort vk in checkKeys)
        {
            if (IsKeyDown(vk)) release.Add(MakeKeyInput(vk, keyUp: true));
        }
        if (release.Count > 0)
        {
            Win32Interop.SendInput((uint)release.Count, release.ToArray(), Marshal.SizeOf<Win32Interop.INPUT>());
        }
        Thread.Sleep(15);
    }

    private static bool IsKeyDown(int vk) => (Win32Interop.GetAsyncKeyState(vk) & 0x8000) != 0;

    private static void SendCtrlCombo(ushort vkLetter)
    {
        var down = new[]
        {
            MakeKeyInput(Win32Interop.VK_LCONTROL, keyUp: false),
            MakeKeyInput(vkLetter, keyUp: false)
        };
        var up = new[]
        {
            MakeKeyInput(vkLetter, keyUp: true),
            MakeKeyInput(Win32Interop.VK_LCONTROL, keyUp: true)
        };
        int size = Marshal.SizeOf<Win32Interop.INPUT>();
        Win32Interop.SendInput((uint)down.Length, down, size);
        Thread.Sleep(15);
        Win32Interop.SendInput((uint)up.Length, up, size);
    }

    private static void SendUnicodeSlice(ReadOnlySpan<char> slice)
    {
        if (slice.IsEmpty) return;
        var inputs = new Win32Interop.INPUT[slice.Length * 2];
        for (int i = 0; i < slice.Length; i++)
        {
            ushort codeUnit = slice[i];
            inputs[2 * i] = new Win32Interop.INPUT
            {
                type = Win32Interop.INPUT_KEYBOARD,
                U = new Win32Interop.InputUnion
                {
                    ki = new Win32Interop.KEYBDINPUT
                    {
                        wVk = 0,
                        wScan = codeUnit,
                        dwFlags = Win32Interop.KEYEVENTF_UNICODE,
                        time = 0,
                        dwExtraInfo = UIntPtr.Zero
                    }
                }
            };
            inputs[2 * i + 1] = new Win32Interop.INPUT
            {
                type = Win32Interop.INPUT_KEYBOARD,
                U = new Win32Interop.InputUnion
                {
                    ki = new Win32Interop.KEYBDINPUT
                    {
                        wVk = 0,
                        wScan = codeUnit,
                        dwFlags = Win32Interop.KEYEVENTF_UNICODE | Win32Interop.KEYEVENTF_KEYUP,
                        time = 0,
                        dwExtraInfo = UIntPtr.Zero
                    }
                }
            };
        }
        int size = Marshal.SizeOf<Win32Interop.INPUT>();
        Win32Interop.SendInput((uint)inputs.Length, inputs, size);
    }

    private static Win32Interop.INPUT MakeKeyInput(ushort vk, bool keyUp)
    {
        uint flags = keyUp ? Win32Interop.KEYEVENTF_KEYUP : 0u;
        if (vk is Win32Interop.VK_RCONTROL or Win32Interop.VK_RMENU or Win32Interop.VK_LWIN or Win32Interop.VK_RWIN)
        {
            flags |= Win32Interop.KEYEVENTF_EXTENDEDKEY;
        }
        return new Win32Interop.INPUT
        {
            type = Win32Interop.INPUT_KEYBOARD,
            U = new Win32Interop.InputUnion
            {
                ki = new Win32Interop.KEYBDINPUT
                {
                    wVk = vk,
                    wScan = (ushort)Win32Interop.MapVirtualKeyW(vk, 0),
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = UIntPtr.Zero
                }
            }
        };
    }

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
