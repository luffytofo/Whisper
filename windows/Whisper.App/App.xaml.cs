using System.Threading;
using System.Windows;
using Whisper.Core;

namespace Whisper.App;

public partial class App : Application
{
    private const string MutexName = @"Local\Whisper.Windows.SingleInstance";
    private const string ActivateEventName = @"Local\Whisper.Windows.ActivateEvent";

    public static bool IsExiting { get; private set; }

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _activateWaitHandle;

    private readonly GlobalHotKeyManager _hotKeyManager = new();
    private readonly FloatingOverlayManager _overlayManager = new();
    private readonly TrayIconManager _trayIconManager = new();
    private readonly WhisperEngine _engine = new();

    private SettingsWindow? _settingsWindow;
    private bool _isProcessingHotKey;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            try
            {
                using EventWaitHandle existingEvent = EventWaitHandle.OpenExisting(ActivateEventName);
                existingEvent.Set();
            }
            catch
            {
                // Best effort signal to existing instance
            }
            Shutdown(0);
            return;
        }

        _activateEvent = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, ActivateEventName);
        _activateWaitHandle = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            (_, _) => Dispatcher.BeginInvoke(() => OpenSettings(tabIndex: 0)),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        var settings = AppSettings.Shared;
        settings.HotKeyChanged += SyncHotKeyRegistration;
        settings.ProfilesChanged += TriggerBackgroundPrewarm;

        _trayIconManager.OpenSettingsRequested += OpenSettings;
        _trayIconManager.QuitRequested += QuitApplication;
        _trayIconManager.Initialize();

        SyncHotKeyRegistration();
        TriggerBackgroundPrewarm();

        _ = Task.Run(async () =>
        {
            await Task.Delay(4000);
            await UpdateManager.Shared.CheckForUpdatesAsync(silent: true);
        });

        bool startMinimized = e.Args.Any(arg =>
            string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startMinimized)
        {
            OpenSettings(tabIndex: 0);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsExiting = true;
        _activateWaitHandle?.Unregister(null);
        _activateEvent?.Dispose();
        _overlayManager.Dispose();
        _hotKeyManager.Dispose();
        _trayIconManager.Dispose();
        AppSettings.Shared.FlushPendingSaves();
        if (_ownsMutex)
        {
            _singleInstanceMutex?.ReleaseMutex();
            _ownsMutex = false;
        }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    private void SyncHotKeyRegistration()
    {
        var settings = AppSettings.Shared;
        if (settings.IsRecordingShortcut)
        {
            _hotKeyManager.Unregister();
            return;
        }

        bool ok = _hotKeyManager.Register(
            settings.HotKeyModifiers,
            settings.HotKeyVk,
            () => _ = HandleHotKeyTriggeredAsync());

        if (!ok)
        {
            _overlayManager.ShowWarning($"快捷键 {settings.HotKeyDisplayString} 已被其他程序占用，请在设置中更换", null);
        }
        _trayIconManager.UpdateTooltip();
    }

    private void TriggerBackgroundPrewarm()
    {
        List<PassphraseProfile> snapshot = AppSettings.Shared.Profiles.Select(p => p.Clone()).ToList();
        _ = Task.Run(() => _engine.Prewarm(snapshot));
    }

    private async Task HandleHotKeyTriggeredAsync()
    {
        var settings = AppSettings.Shared;
        if (_isProcessingHotKey || settings.IsRecordingShortcut) return;

        _isProcessingHotKey = true;
        _overlayManager.Dismiss();

        try
        {
            SelectionCaptureResult result = await SystemTextBridge.CaptureSelectionAsync(
                settings.HotKeyModifiers,
                settings.HotKeyVk);

            if (result.Capture is null)
            {
                string warnMsg = result.TargetMayBeElevated
                    ? "目标窗口以管理员权限运行，请右键以管理员身份启动 Whisper"
                    : $"未检测到选中文字，请先选中文字再按 {settings.HotKeyDisplayString}";
                _overlayManager.ShowWarning(warnMsg, null);
                return;
            }

            SelectionCapture capture = result.Capture;
            List<PassphraseProfile> profiles = settings.Profiles.Select(p => p.Clone()).ToList();
            Guid prefId = settings.SelectedProfileId;

            using var analyzeHudCts = new CancellationTokenSource();
            bool analyzeHudShown = false;
            bool clipboardRestored = false;
            _ = ShowDelayedProcessingHudAsync("正在识别密文…", capture.CursorAnchorRect, analyzeHudCts.Token, () => analyzeHudShown = true);

            MultiProfileAnalysis analysis;
            try
            {
                analysis = await Task.Run(() =>
                    _engine.AnalyzeForMultiProfile(
                        capture.Text,
                        profiles,
                        prefId,
                        onPartialDecrypted: (partialText, matchedProf) =>
                        {
                            Dispatcher.BeginInvoke(() =>
                            {
                                analyzeHudCts.Cancel();
                                analyzeHudShown = false;
                                if (!clipboardRestored)
                                {
                                    clipboardRestored = true;
                                    SystemTextBridge.RestoreClipboardText(capture.SavedClipboardText);
                                }
                                string? badge = profiles.Count > 1 ? matchedProf.Name : null;
                                _overlayManager.UpdateStreamingDecrypted(partialText, badge, isFinal: false, capture.CursorAnchorRect);
                            });
                        }));
            }
            finally
            {
                analyzeHudCts.Cancel();
            }

            switch (analysis.Kind)
            {
                case MultiProfileAnalysisKind.Decrypted:
                    if (!clipboardRestored)
                    {
                        clipboardRestored = true;
                        SystemTextBridge.RestoreClipboardText(capture.SavedClipboardText);
                    }
                    string? badge = profiles.Count > 1 ? analysis.Match!.Profile.Name : null;
                    _overlayManager.UpdateStreamingDecrypted(analysis.Match!.Plaintext, badge, isFinal: true, capture.CursorAnchorRect);
                    break;

                case MultiProfileAnalysisKind.Error:
                    if (!clipboardRestored)
                    {
                        SystemTextBridge.RestoreClipboardText(capture.SavedClipboardText);
                    }
                    _overlayManager.ShowWarning(analysis.TextOrError ?? "解析失败", capture.CursorAnchorRect);
                    break;

                case MultiProfileAnalysisKind.NeedsEncryption:
                    if (analyzeHudShown) _overlayManager.Dismiss();
                    string plaintext = analysis.TextOrError!;
                    Win32Interop.RECT sendAnchor = capture.CaretAnchorRect ?? capture.CursorAnchorRect;
                    if (profiles.Count <= 1)
                    {
                        await PerformEncryptAndReplaceAsync(plaintext, settings.SelectedProfile.Clone(), capture, sendAnchor);
                    }
                    else
                    {
                        _isProcessingHotKey = false;
                        _overlayManager.ShowProfilePicker(
                            profiles,
                            prefId,
                            sendAnchor,
                            onSelect: chosen => _ = PerformEncryptAfterPickerAsync(plaintext, chosen.Clone(), capture, sendAnchor),
                            onCancel: () => SystemTextBridge.RestoreClipboardText(capture.SavedClipboardText));
                        return;
                    }
                    break;
            }
        }
        finally
        {
            _isProcessingHotKey = false;
        }
    }

    private async Task PerformEncryptAfterPickerAsync(string plaintext, PassphraseProfile chosen, SelectionCapture capture, Win32Interop.RECT sendAnchor)
    {
        if (_isProcessingHotKey) return;
        _isProcessingHotKey = true;
        try
        {
            await PerformEncryptAndReplaceAsync(plaintext, chosen, capture, sendAnchor);
        }
        finally
        {
            _isProcessingHotKey = false;
        }
    }

    private async Task PerformEncryptAndReplaceAsync(string plaintext, PassphraseProfile chosen, SelectionCapture capture, Win32Interop.RECT sendAnchor)
    {
        var settings = AppSettings.Shared;
        settings.SelectProfile(chosen.Id);

        string hudLabel = chosen.EncodingStyle.IsSpokenStyle() ? "正在生成自然口语…" : "正在加密转换…";
        using var encryptHudCts = new CancellationTokenSource();
        _ = ShowDelayedProcessingHudAsync(hudLabel, sendAnchor, encryptHudCts.Token, null);

        var replacer = SystemTextBridge.BeginStreamingReplacement(
            capture.TargetHwnd,
            capture.SavedClipboardText,
            settings.HotKeyModifiers,
            settings.HotKeyVk);

        try
        {
            int canceledHud = 0;
            string disguised = await Task.Run(() => _engine.Encrypt(
                plaintext,
                chosen,
                onStreamDelta: delta =>
                {
                    if (Interlocked.Exchange(ref canceledHud, 1) == 0)
                    {
                        encryptHudCts.Cancel();
                    }
                    replacer.AppendDelta(delta);
                }));
            encryptHudCts.Cancel();
            await replacer.CompleteAsync(disguised);

            string? toastName = settings.Profiles.Count > 1 ? chosen.Name : null;
            _overlayManager.ShowEncryptedToast(toastName, sendAnchor);
        }
        catch (Exception ex)
        {
            encryptHudCts.Cancel();
            SystemTextBridge.RestoreClipboardText(capture.SavedClipboardText);
            _overlayManager.ShowWarning($"加密失败：{ex.Message}", sendAnchor);
        }
    }

    private async Task ShowDelayedProcessingHudAsync(
        string message,
        Win32Interop.RECT anchorRect,
        CancellationToken token,
        Action? onShown)
    {
        try
        {
            await Task.Delay(60, token);
            if (!token.IsCancellationRequested && _isProcessingHotKey)
            {
                onShown?.Invoke();
                _overlayManager.ShowProcessing(message, anchorRect);
            }
        }
        catch (TaskCanceledException)
        {
            // Completed within 60ms — zero flicker
        }
    }

    private void OpenSettings(int tabIndex)
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(tabIndex);
            _settingsWindow.Show();
        }
        else
        {
            _settingsWindow.SelectTab(tabIndex);
            if (!_settingsWindow.IsVisible) _settingsWindow.Show();
            if (_settingsWindow.WindowState == WindowState.Minimized)
                _settingsWindow.WindowState = WindowState.Normal;
        }
        _settingsWindow.Activate();
    }

    private void QuitApplication()
    {
        IsExiting = true;
        _settingsWindow?.Close();
        Shutdown(0);
    }
}
