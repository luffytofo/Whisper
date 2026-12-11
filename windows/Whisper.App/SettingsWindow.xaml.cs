using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Whisper.Core;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;

namespace Whisper.App;

public partial class SettingsWindow : Window
{
    private readonly WhisperEngine _engine = new();
    private Guid _editingGroupId;
    private EncodingStyle? _playgroundStyleOverride;
    private bool _isSyncingUi;
    private bool _isRecordingHotKey;

    public SettingsWindow(int initialTab = 0)
    {
        InitializeComponent();

        Version? ver = Assembly.GetExecutingAssembly().GetName().Version;
        if (ver is not null)
        {
            FooterVersionText.Text = $"v{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
        }

        _editingGroupId = AppSettings.Shared.SelectedProfileId;
        AppSettings.Shared.SettingsChanged += OnSettingsChanged;
        UpdateManager.Shared.StateChanged += OnUpdateStateChanged;

        PreviewKeyDown += OnWindowPreviewKeyDown;
        Deactivated += (_, _) => StopHotKeyRecording();

        RefreshAllUi();
        RefreshUpdateFooter(UpdateManager.Shared.State);
        SelectTab(initialTab);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Win32Interop.EnableDarkTitleBar(new WindowInteropHelper(this).Handle);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        StopHotKeyRecording();
        AppSettings.Shared.FlushPendingSaves();
        if (!App.IsExiting)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        AppSettings.Shared.SettingsChanged -= OnSettingsChanged;
        UpdateManager.Shared.StateChanged -= OnUpdateStateChanged;
        base.OnClosing(e);
    }

    public void SelectTab(int tabIndex)
    {
        int clamped = Math.Clamp(tabIndex, 0, 2);
        AppSettings.Shared.ActiveSettingsTab = clamped;

        TabGeneralPanel.Visibility = clamped == 0 ? Visibility.Visible : Visibility.Collapsed;
        TabGroupsPanel.Visibility = clamped == 1 ? Visibility.Visible : Visibility.Collapsed;
        TabPlaygroundPanel.Visibility = clamped == 2 ? Visibility.Visible : Visibility.Collapsed;

        UpdateTabButtonStyle(TabBtn0, clamped == 0);
        UpdateTabButtonStyle(TabBtn1, clamped == 1);
        UpdateTabButtonStyle(TabBtn2, clamped == 2);

        if (clamped != 0)
        {
            StopHotKeyRecording();
        }
    }

    private static void UpdateTabButtonStyle(Button btn, bool active)
    {
        btn.Background = active ? MakeBrush("#2B334B") : Brushes.Transparent;
        btn.Foreground = active ? MakeBrush("#FFFFFF") : MakeBrush("#94A0B8");
        btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void OnSettingsChanged()
    {
        Dispatcher.BeginInvoke(RefreshAllUi);
    }

    private void RefreshAllUi()
    {
        _isSyncingUi = true;
        try
        {
            var s = AppSettings.Shared;
            StartupCheckBox.IsChecked = s.LaunchAtStartup;

            string hk = s.HotKeyDisplayString;
            if (!_isRecordingHotKey)
            {
                HotKeyRecordButton.Content = hk;
            }
            GuideSendHotKeyBadge.Text = hk;
            PlaygroundSmartBtn.Content = $"🪄 智能识别（同 {hk}）";
            GeneralGroupsSummaryText.Text = $"已配置 {s.Profiles.Count} 个分组 · 默认首选「{s.SelectedProfile.Name}」";

            if (!s.Profiles.Any(p => p.Id == _editingGroupId))
            {
                _editingGroupId = s.SelectedProfileId;
            }

            RebuildGroupsList();
            RefreshEditingGroupDetails();
            RebuildPlaygroundCombo();
        }
        finally
        {
            _isSyncingUi = false;
        }
    }

    private void RebuildGroupsList()
    {
        GroupsListPanel.Children.Clear();
        var s = AppSettings.Shared;
        foreach (PassphraseProfile p in s.Profiles)
        {
            bool isSelected = p.Id == _editingGroupId;
            bool isDefault = p.Id == s.SelectedProfileId;

            var row = new DockPanel { LastChildFill = true };
            if (isDefault)
            {
                var defPill = new Border
                {
                    Background = MakeBrush("#1D3D7A"),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(5, 1, 5, 1),
                    Margin = new Thickness(6, 0, 0, 0),
                    Child = new TextBlock
                    {
                        Text = "默认",
                        FontSize = 9.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = MakeBrush("#93C5FD")
                    }
                };
                DockPanel.SetDock(defPill, Dock.Right);
                row.Children.Add(defPill);
            }

            row.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(p.Name) ? "未命名分组" : p.Name,
                FontSize = 12.5,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = isSelected ? Brushes.White : MakeBrush("#DCE3F2"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });

            var itemBorder = new Border
            {
                Background = isSelected ? MakeBrush("#2563EB") : Brushes.Transparent,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 7, 9, 7),
                Margin = new Thickness(0, 1.5, 0, 1.5),
                Cursor = Cursors.Hand,
                Child = row
            };
            Guid targetId = p.Id;
            itemBorder.MouseLeftButtonUp += (_, _) =>
            {
                _editingGroupId = targetId;
                RefreshAllUi();
            };

            GroupsListPanel.Children.Add(itemBorder);
        }
    }

    private void RefreshEditingGroupDetails()
    {
        var s = AppSettings.Shared;
        PassphraseProfile profile = s.Profiles.FirstOrDefault(p => p.Id == _editingGroupId) ?? s.Profiles[0];

        if (GroupNameBox.Text != profile.Name)
        {
            GroupNameBox.Text = profile.Name;
        }
        if (GroupPassHiddenBox.Password != profile.Passphrase)
        {
            GroupPassHiddenBox.Password = profile.Passphrase;
        }
        if (GroupPassVisibleBox.Text != profile.Passphrase)
        {
            GroupPassVisibleBox.Text = profile.Passphrase;
        }
        RebuildEncodingStyleCombo(profile.EncodingStyle);
        EncodingStyleHintText.Text = profile.EncodingStyle.Subtitle();

        bool isDefault = profile.Id == s.SelectedProfileId;
        SetDefaultGroupBtn.IsEnabled = !isDefault;
        SetDefaultGroupBtn.Content = isDefault ? "当前默认" : "设为默认";
        DeleteGroupBtn.IsEnabled = s.Profiles.Count > 1;

        if (profile.IsPublicDefault)
        {
            SecurityBannerBorder.Background = MakeBrush("#282114");
            SecurityBannerBorder.BorderBrush = MakeBrush("#664A19");
            SecurityBadgeText.Text = "⚠ 公开默认口令 · 仅防肩窥";
            SecurityBadgeText.Foreground = MakeBrush("#FBBF24");
            SecurityHintText.Text = "口令 whisper-public-default-v1 已在开源代码中公开，仅适合日常防旁人肩窥与上手体验；个人私密对话请生成强密钥。";
        }
        else if (profile.HasHighEntropyKeyFormat)
        {
            SecurityBannerBorder.Background = MakeBrush("#132822");
            SecurityBannerBorder.BorderBrush = MakeBrush("#225847");
            SecurityBadgeText.Text = "🛡 140-bit 硬件随机高强密钥";
            SecurityBadgeText.Foreground = MakeBrush("#34D399");
            SecurityHintText.Text = "配合 64 MiB Argon2id 内存硬化与 ChaCha20-Poly1305 认证加密，离线穷举在算力上不可行。";
        }
        else
        {
            SecurityBannerBorder.Background = MakeBrush("#19223B");
            SecurityBannerBorder.BorderBrush = MakeBrush("#314678");
            SecurityBadgeText.Text = "🔐 自定私密口令 · Argon2id 保护";
            SecurityBadgeText.Foreground = MakeBrush("#93C5FD");
            SecurityHintText.Text = "建议采用 10 位以上混合短语，或点击下方一键生成 140-bit 硬件强随机密钥。";
        }
    }

    private void RebuildEncodingStyleCombo(EncodingStyle selected)
    {
        EncodingStyleCombo.Items.Clear();
        int selectedIndex = 0;
        for (int i = 0; i < EncodingStyleExtensions.AllStyles.Length; i++)
        {
            EncodingStyle st = EncodingStyleExtensions.AllStyles[i];
            EncodingStyleCombo.Items.Add(new ComboBoxItem
            {
                Content = st.DisplayName(),
                Tag = st
            });
            if (st == selected) selectedIndex = i;
        }
        EncodingStyleCombo.SelectedIndex = selectedIndex;
    }

    private void RebuildPlaygroundCombo()
    {
        var s = AppSettings.Shared;
        PlaygroundStyleCombo.Items.Clear();
        PlaygroundStyleCombo.Items.Add(new ComboBoxItem
        {
            Content = $"跟随分组（{s.SelectedProfile.EncodingStyle.ShortBadge()}）",
            Tag = null
        });
        int styleIdx = 0;
        for (int i = 0; i < EncodingStyleExtensions.AllStyles.Length; i++)
        {
            EncodingStyle st = EncodingStyleExtensions.AllStyles[i];
            PlaygroundStyleCombo.Items.Add(new ComboBoxItem
            {
                Content = st.DisplayName(),
                Tag = st
            });
            if (_playgroundStyleOverride.HasValue && _playgroundStyleOverride.Value == st)
            {
                styleIdx = i + 1;
            }
        }
        PlaygroundStyleCombo.SelectedIndex = styleIdx;

        PlaygroundProfileCombo.Items.Clear();
        int selectedIndex = 0;
        for (int i = 0; i < s.Profiles.Count; i++)
        {
            PassphraseProfile p = s.Profiles[i];
            PlaygroundProfileCombo.Items.Add(new ComboBoxItem
            {
                Content = string.IsNullOrWhiteSpace(p.Name) ? "未命名分组" : p.Name,
                Tag = p.Id
            });
            if (p.Id == s.SelectedProfileId)
            {
                selectedIndex = i;
            }
        }
        PlaygroundProfileCombo.SelectedIndex = selectedIndex;
    }

    // MARK: - Event Handlers

    private void OnTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out int tab))
        {
            SelectTab(tab);
        }
    }

    private void OnJumpToGroupsClick(object sender, RoutedEventArgs e) => SelectTab(1);

    private void OnStartupChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi) return;
        AppSettings.Shared.LaunchAtStartup = StartupCheckBox.IsChecked == true;
    }

    private void OnHotKeyRecordClick(object sender, RoutedEventArgs e)
    {
        if (_isRecordingHotKey)
        {
            StopHotKeyRecording();
            return;
        }
        _isRecordingHotKey = true;
        AppSettings.Shared.IsRecordingShortcut = true;
        AppSettings.Shared.SetHotKey(AppSettings.Shared.HotKeyModifiers, AppSettings.Shared.HotKeyVk);
        HotKeyRecordButton.Content = "请按下组合键...";
        HotKeyRecordButton.BorderBrush = MakeBrush("#3B82F6");
        Focus();
    }

    private void OnHotKeyResetClick(object sender, RoutedEventArgs e)
    {
        StopHotKeyRecording();
        AppSettings.Shared.ResetHotKeyToDefault();
    }

    private void StopHotKeyRecording()
    {
        if (!_isRecordingHotKey) return;
        _isRecordingHotKey = false;
        AppSettings.Shared.IsRecordingShortcut = false;
        HotKeyRecordButton.Content = AppSettings.Shared.HotKeyDisplayString;
        HotKeyRecordButton.BorderBrush = MakeBrush("#343D56");
        // Trigger re-registration
        AppSettings.Shared.SetHotKey(AppSettings.Shared.HotKeyModifiers, AppSettings.Shared.HotKeyVk);
    }

    private void OnWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!_isRecordingHotKey) return;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            e.Handled = true;
            StopHotKeyRecording();
            return;
        }

        if (GlobalHotKeyManager.TryFromWpfModifiers(Keyboard.Modifiers, key, out uint mods, out uint vk))
        {
            e.Handled = true;
            _isRecordingHotKey = false;
            AppSettings.Shared.IsRecordingShortcut = false;
            HotKeyRecordButton.BorderBrush = MakeBrush("#343D56");
            AppSettings.Shared.SetHotKey(mods, vk);
        }
    }

    private void OnAddGroupClick(object sender, RoutedEventArgs e)
    {
        PassphraseProfile created = AppSettings.Shared.AddProfile(
            $"秘密分组 {AppSettings.Shared.Profiles.Count}",
            PassphraseProfile.GenerateHighEntropyKey(),
            EncodingStyle.HanziDot);
        _editingGroupId = created.Id;
        RefreshAllUi();
    }

    private void OnSetDefaultGroupClick(object sender, RoutedEventArgs e)
    {
        AppSettings.Shared.SelectProfile(_editingGroupId);
    }

    private void OnDeleteGroupClick(object sender, RoutedEventArgs e)
    {
        AppSettings.Shared.DeleteProfile(_editingGroupId);
    }

    private void OnGroupNameChanged(object sender, TextChangedEventArgs e)
    {
        if (_isSyncingUi) return;
        AppSettings.Shared.UpdateProfile(_editingGroupId, name: GroupNameBox.Text);
    }

    private void OnGroupPassHiddenChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi) return;
        string pass = GroupPassHiddenBox.Password;
        _isSyncingUi = true;
        GroupPassVisibleBox.Text = pass;
        _isSyncingUi = false;
        AppSettings.Shared.UpdateProfile(_editingGroupId, passphrase: pass);
    }

    private void OnGroupPassVisibleChanged(object sender, TextChangedEventArgs e)
    {
        if (_isSyncingUi) return;
        string pass = GroupPassVisibleBox.Text;
        _isSyncingUi = true;
        GroupPassHiddenBox.Password = pass;
        _isSyncingUi = false;
        AppSettings.Shared.UpdateProfile(_editingGroupId, passphrase: pass);
    }

    private void OnRevealPassphraseChanged(object sender, RoutedEventArgs e)
    {
        bool reveal = RevealPassphraseCheckBox.IsChecked == true;
        GroupPassVisibleBox.Visibility = reveal ? Visibility.Visible : Visibility.Collapsed;
        GroupPassHiddenBox.Visibility = reveal ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnGenerateKeyClick(object sender, RoutedEventArgs e)
    {
        string key = PassphraseProfile.GenerateHighEntropyKey();
        AppSettings.Shared.UpdateProfile(_editingGroupId, passphrase: key);
        AppSettings.Shared.FlushPendingSaves();
    }

    private void OnCopyPassphraseClick(object sender, RoutedEventArgs e)
    {
        PassphraseProfile? p = AppSettings.Shared.Profiles.FirstOrDefault(x => x.Id == _editingGroupId);
        if (p is null) return;
        SystemTextBridge.CopySensitiveText(p.Passphrase, autoClearSeconds: 30);
        CopyPassphraseBtn.Content = "✓ 已复制";
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            CopyPassphraseBtn.Content = "复制口令";
        };
        t.Start();
    }

    private void OnEncodingStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi) return;
        if (EncodingStyleCombo.SelectedItem is ComboBoxItem item && item.Tag is EncodingStyle style)
        {
            AppSettings.Shared.UpdateProfile(_editingGroupId, encodingStyle: style);
        }
    }

    private void OnPlaygroundStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi) return;
        if (PlaygroundStyleCombo.SelectedItem is ComboBoxItem item)
        {
            _playgroundStyleOverride = item.Tag is EncodingStyle st ? st : null;
        }
    }

    private void OnPlaygroundProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi) return;
        if (PlaygroundProfileCombo.SelectedItem is ComboBoxItem item && item.Tag is Guid id)
        {
            AppSettings.Shared.SelectProfile(id);
        }
    }

    private void OnPlaygroundClearClick(object sender, RoutedEventArgs e)
    {
        PlaygroundInputBox.Text = "";
        PlaygroundOutputBox.Text = "";
        PlaygroundStatusText.Text = "已清空";
    }

    private bool _isPlaygroundBusy;
    private System.Windows.Threading.DispatcherTimer? _playgroundStreamTimer;

    private void StartSmoothPlaygroundReveal(string currentShown, string fullTarget, Action onDone)
    {
        _playgroundStreamTimer?.Stop();
        _playgroundStreamTimer = null;
        if (string.IsNullOrEmpty(fullTarget))
        {
            PlaygroundOutputBox.Text = "";
            onDone();
            return;
        }

        int idx = currentShown == fullTarget
            ? Math.Min(fullTarget.Length, Math.Clamp((fullTarget.Length + 5) / 6, 2, 6))
            : Math.Min(currentShown.Length, fullTarget.Length);
        if (idx < fullTarget.Length && idx > 0 && char.IsHighSurrogate(fullTarget[idx - 1]))
        {
            idx++;
        }

        if (idx >= fullTarget.Length)
        {
            PlaygroundOutputBox.Text = fullTarget;
            onDone();
            return;
        }

        PlaygroundOutputBox.Text = fullTarget[..idx];
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            int rem = fullTarget.Length - idx;
            if (rem <= 0)
            {
                timer.Stop();
                _playgroundStreamTimer = null;
                PlaygroundOutputBox.Text = fullTarget;
                onDone();
                return;
            }
            int step = Math.Max(4, (rem + 4) / 5);
            int next = Math.Min(fullTarget.Length, idx + step);
            if (next < fullTarget.Length && next > 0 && char.IsHighSurrogate(fullTarget[next - 1]))
            {
                next++;
            }
            idx = next;
            PlaygroundOutputBox.Text = fullTarget[..idx];
            if (idx >= fullTarget.Length)
            {
                timer.Stop();
                _playgroundStreamTimer = null;
                onDone();
            }
        };
        _playgroundStreamTimer = timer;
        timer.Start();
    }

    private async void OnPlaygroundEncryptClick(object sender, RoutedEventArgs e)
    {
        if (_isPlaygroundBusy) return;
        string input = PlaygroundInputBox.Text;
        PassphraseProfile profile = AppSettings.Shared.SelectedProfile.Clone();
        if (_playgroundStyleOverride.HasValue)
        {
            profile.EncodingStyle = _playgroundStyleOverride.Value;
        }
        _playgroundStreamTimer?.Stop();
        _playgroundStreamTimer = null;
        PlaygroundOutputBox.Text = "";
        _isPlaygroundBusy = true;
        PlaygroundEncryptBtn.IsEnabled = false;
        PlaygroundSmartBtn.IsEnabled = false;
        PlaygroundStatusText.Text = profile.EncodingStyle.IsSpokenStyle()
            ? "⏳ 正在流式生成自然口语..."
            : "⏳ 正在加盐加密...";
        bool revealing = false;
        try
        {
            var accum = new StringBuilder();
            var sw = Stopwatch.StartNew();
            string cipher = await Task.Run(() => _engine.Encrypt(
                input,
                profile,
                onStreamDelta: delta =>
                {
                    string snap;
                    lock (accum)
                    {
                        accum.Append(delta);
                        snap = accum.ToString();
                    }
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_isPlaygroundBusy && _playgroundStreamTimer is null)
                        {
                            PlaygroundOutputBox.Text = snap;
                        }
                    });
                }));
            sw.Stop();
            int runeCount = cipher.EnumerateRunes().Count();
            long ms = Math.Max(1, sw.ElapsedMilliseconds);
            PlaygroundStatusText.Text = $"已用「{profile.Name} · {profile.EncodingStyle.ShortBadge()}」加密 · {runeCount} 字符 · {ms} ms";
            revealing = true;
            StartSmoothPlaygroundReveal(PlaygroundOutputBox.Text, cipher, () =>
            {
                _isPlaygroundBusy = false;
                PlaygroundEncryptBtn.IsEnabled = true;
                PlaygroundSmartBtn.IsEnabled = true;
            });
        }
        catch (Exception ex)
        {
            PlaygroundStatusText.Text = $"转换失败：{ex.Message}";
        }
        finally
        {
            if (!revealing)
            {
                _isPlaygroundBusy = false;
                PlaygroundEncryptBtn.IsEnabled = true;
                PlaygroundSmartBtn.IsEnabled = true;
            }
        }
    }

    private async void OnPlaygroundSmartClick(object sender, RoutedEventArgs e)
    {
        if (_isPlaygroundBusy) return;
        string input = PlaygroundInputBox.Text;
        var profiles = AppSettings.Shared.Profiles.Select(p => p.Clone()).ToList();
        Guid prefId = AppSettings.Shared.SelectedProfileId;
        PassphraseProfile active = AppSettings.Shared.SelectedProfile.Clone();
        if (_playgroundStyleOverride.HasValue)
        {
            active.EncodingStyle = _playgroundStyleOverride.Value;
        }

        _playgroundStreamTimer?.Stop();
        _playgroundStreamTimer = null;
        PlaygroundOutputBox.Text = "";
        _isPlaygroundBusy = true;
        PlaygroundEncryptBtn.IsEnabled = false;
        PlaygroundSmartBtn.IsEnabled = false;
        PlaygroundStatusText.Text = "⏳ 正在智能识别...";
        bool revealing = false;
        try
        {
            var sw = Stopwatch.StartNew();
            MultiProfileAnalysis analysis = await Task.Run(() =>
                _engine.AnalyzeForMultiProfile(
                    input,
                    profiles,
                    prefId,
                    onPartialDecrypted: (partialPlain, _) =>
                    {
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (_isPlaygroundBusy && _playgroundStreamTimer is null)
                            {
                                PlaygroundOutputBox.Text = partialPlain;
                            }
                        });
                    }));

            switch (analysis.Kind)
            {
                case MultiProfileAnalysisKind.Decrypted:
                    sw.Stop();
                    PlaygroundStatusText.Text = $"识别为加密文本 → 匹配「{analysis.Match!.Profile.Name}」还原成功 · {Math.Max(1, sw.ElapsedMilliseconds)} ms";
                    revealing = true;
                    StartSmoothPlaygroundReveal(PlaygroundOutputBox.Text, analysis.Match.Plaintext, () =>
                    {
                        _isPlaygroundBusy = false;
                        PlaygroundEncryptBtn.IsEnabled = true;
                        PlaygroundSmartBtn.IsEnabled = true;
                    });
                    break;
                case MultiProfileAnalysisKind.NeedsEncryption:
                    PlaygroundStatusText.Text = active.EncodingStyle.IsSpokenStyle()
                        ? "⏳ 识别为明文，正在流式生成自然口语..."
                        : "⏳ 识别为明文，正在加密...";
                    var accum = new StringBuilder();
                    string cipher = await Task.Run(() => _engine.Encrypt(
                        analysis.TextOrError!,
                        active,
                        onStreamDelta: delta =>
                        {
                            string snap;
                            lock (accum)
                            {
                                accum.Append(delta);
                                snap = accum.ToString();
                            }
                            Dispatcher.BeginInvoke(() =>
                            {
                                if (_isPlaygroundBusy && _playgroundStreamTimer is null)
                                {
                                    PlaygroundOutputBox.Text = snap;
                                }
                            });
                        }));
                    sw.Stop();
                    int runeCount = cipher.EnumerateRunes().Count();
                    PlaygroundStatusText.Text = $"识别为明文 → 已用「{active.Name} · {active.EncodingStyle.ShortBadge()}」加密（{runeCount} 字符 · {Math.Max(1, sw.ElapsedMilliseconds)} ms）";
                    revealing = true;
                    StartSmoothPlaygroundReveal(PlaygroundOutputBox.Text, cipher, () =>
                    {
                        _isPlaygroundBusy = false;
                        PlaygroundEncryptBtn.IsEnabled = true;
                        PlaygroundSmartBtn.IsEnabled = true;
                    });
                    break;
                case MultiProfileAnalysisKind.Error:
                    PlaygroundStatusText.Text = analysis.TextOrError ?? "无法处理输入内容";
                    break;
            }
        }
        catch (Exception ex)
        {
            PlaygroundStatusText.Text = $"处理失败：{ex.Message}";
        }
        finally
        {
            if (!revealing)
            {
                _isPlaygroundBusy = false;
                PlaygroundEncryptBtn.IsEnabled = true;
                PlaygroundSmartBtn.IsEnabled = true;
            }
        }
    }

    private void OnPlaygroundUseOutputClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(PlaygroundOutputBox.Text))
        {
            PlaygroundInputBox.Text = PlaygroundOutputBox.Text;
            PlaygroundOutputBox.Text = "";
            PlaygroundStatusText.Text = "已填入输入区，可点击「智能识别」验证还原效果";
        }
    }

    private void OnPlaygroundCopyResultClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(PlaygroundOutputBox.Text))
        {
            SystemTextBridge.CopySensitiveText(PlaygroundOutputBox.Text, autoClearSeconds: 30);
            PlaygroundStatusText.Text = "已复制结果（已开启剪贴板隐私保护，30 秒后自动清空）";
        }
    }

    private void OnUpdateStateChanged(UpdateState state)
    {
        Dispatcher.BeginInvoke(() => RefreshUpdateFooter(state));
    }

    private void RefreshUpdateFooter(UpdateState state)
    {
        string ver = UpdateManager.Shared.CurrentVersion;
        switch (state.Kind)
        {
            case UpdateStateKind.Idle:
                FooterVersionText.Text = $"v{ver}";
                FooterVersionText.Foreground = MakeBrush("#6E7891");
                FooterUpdateButton.Content = "检查更新";
                FooterUpdateButton.Background = Brushes.Transparent;
                FooterUpdateButton.Foreground = MakeBrush("#93A3C0");
                FooterUpdateButton.BorderBrush = MakeBrush("#2C344A");
                FooterUpdateButton.IsEnabled = true;
                FooterUpdateButton.Visibility = Visibility.Visible;
                break;
            case UpdateStateKind.Checking:
                FooterVersionText.Text = "检查更新中...";
                FooterVersionText.Foreground = MakeBrush("#94A3B8");
                FooterUpdateButton.Visibility = Visibility.Collapsed;
                break;
            case UpdateStateKind.UpToDate:
                FooterVersionText.Text = $"✓ 已是最新 v{ver}";
                FooterVersionText.Foreground = MakeBrush("#34D399");
                FooterUpdateButton.Visibility = Visibility.Collapsed;
                break;
            case UpdateStateKind.Available when state.Release is not null:
                FooterVersionText.Text = $"v{ver}";
                FooterVersionText.Foreground = MakeBrush("#6E7891");
                FooterUpdateButton.Content = $"⬇ 发现 v{state.Release.Version} · 自动更新";
                FooterUpdateButton.Background = MakeBrush("#2563EB");
                FooterUpdateButton.Foreground = Brushes.White;
                FooterUpdateButton.BorderBrush = MakeBrush("#3B82F6");
                FooterUpdateButton.IsEnabled = true;
                FooterUpdateButton.Visibility = Visibility.Visible;
                break;
            case UpdateStateKind.Downloading when state.Release is not null:
                FooterVersionText.Text = $"正在下载 v{state.Release.Version} ({(int)(state.Progress * 100)}%)";
                FooterVersionText.Foreground = MakeBrush("#60A5FA");
                FooterUpdateButton.Visibility = Visibility.Collapsed;
                break;
            case UpdateStateKind.Installing when state.Release is not null:
                FooterVersionText.Text = $"正在校验并安装 v{state.Release.Version}...";
                FooterVersionText.Foreground = MakeBrush("#60A5FA");
                FooterUpdateButton.Visibility = Visibility.Collapsed;
                break;
            case UpdateStateKind.Error:
                FooterVersionText.Text = state.Message ?? "检查更新失败";
                FooterVersionText.Foreground = MakeBrush("#F59E0B");
                FooterUpdateButton.Content = "重试";
                FooterUpdateButton.Background = Brushes.Transparent;
                FooterUpdateButton.Foreground = MakeBrush("#60A5FA");
                FooterUpdateButton.BorderBrush = MakeBrush("#2C344A");
                FooterUpdateButton.IsEnabled = true;
                FooterUpdateButton.Visibility = Visibility.Visible;
                break;
        }
    }

    private void OnFooterUpdateClick(object sender, RoutedEventArgs e)
    {
        UpdateState st = UpdateManager.Shared.State;
        if (st.Kind == UpdateStateKind.Available && st.Release is not null)
        {
            _ = UpdateManager.Shared.DownloadAndInstallAsync(st.Release);
        }
        else
        {
            _ = UpdateManager.Shared.CheckForUpdatesAsync(silent: false);
        }
    }

    private static Brush MakeBrush(string hex) =>
        (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
}
