using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Whisper.Core;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;

namespace Whisper.App;

public sealed class FloatingOverlayManager : IDisposable
{
    private Window? _activeWindow;
    private IntPtr _activeHwnd;
    private DispatcherTimer? _autoDismissTimer;
    private DispatcherTimer? _streamRevealTimer;
    private TextBox? _streamBodyBox;
    private Border? _streamPulseDot;
    private string _streamLatestFullText = "";
    private int _streamRevealedUtf16;
    private bool _streamProducerDone;
    private Win32Interop.RECT _streamAnchorRect;

    private IntPtr _keyboardHook = IntPtr.Zero;
    private IntPtr _mouseHook = IntPtr.Zero;
    private Win32Interop.HookProc? _keyboardHookProc;
    private Win32Interop.HookProc? _mouseHookProc;

    // Profile picker interactive state
    private IReadOnlyList<PassphraseProfile>? _pickerProfiles;
    private List<Border>? _pickerRowBorders;
    private List<TextBlock>? _pickerBadges;
    private List<TextBlock>? _pickerNames;
    private List<TextBlock>? _pickerArrows;
    private int _pickerIndex;
    private Action<PassphraseProfile>? _pickerSelectCallback;
    private Action? _pickerCancelCallback;
    private bool _pickerHandled;

    public void Dismiss()
    {
        _autoDismissTimer?.Stop();
        _autoDismissTimer = null;
        _streamRevealTimer?.Stop();
        _streamRevealTimer = null;
        _streamBodyBox = null;
        _streamPulseDot = null;
        _streamLatestFullText = "";
        _streamRevealedUtf16 = 0;
        _streamProducerDone = false;
        UninstallHooks();

        if (_pickerProfiles is not null && !_pickerHandled)
        {
            var cancel = _pickerCancelCallback;
            ResetPickerState();
            cancel?.Invoke();
        }
        else
        {
            ResetPickerState();
        }

        if (_activeWindow is not null)
        {
            var win = _activeWindow;
            _activeWindow = null;
            _activeHwnd = IntPtr.Zero;
            win.Close();
        }
    }

    public void Dispose() => Dismiss();

    public void ShowDecrypted(string plaintext, string? matchedProfileName, Win32Interop.RECT anchorRect) =>
        UpdateStreamingDecrypted(plaintext, matchedProfileName, isFinal: true, anchorRect);

    public void UpdateStreamingDecrypted(
        string partialOrFinalText,
        string? matchedProfileName,
        bool isFinal,
        Win32Interop.RECT anchorRect)
    {
        if (_streamBodyBox is not null && _activeWindow is not null)
        {
            _streamLatestFullText = partialOrFinalText;
            _streamProducerDone = isFinal;
            _streamAnchorRect = anchorRect;
            if (_streamRevealTimer is null && (_streamRevealedUtf16 < _streamLatestFullText.Length || !isFinal))
            {
                StartStreamRevealTimer();
            }
            else if (isFinal && _streamRevealedUtf16 >= _streamLatestFullText.Length)
            {
                if (_streamPulseDot is not null) _streamPulseDot.Visibility = Visibility.Collapsed;
                RepositionActiveWindowAbove(_streamAnchorRect);
            }
            return;
        }

        Dismiss();

        _streamLatestFullText = partialOrFinalText;
        _streamProducerDone = isFinal;
        _streamAnchorRect = anchorRect;

        int initLen = Math.Min(partialOrFinalText.Length, Math.Clamp((partialOrFinalText.Length + 5) / 6, 2, 6));
        if (initLen < partialOrFinalText.Length && initLen > 0 && char.IsHighSurrogate(partialOrFinalText[initLen - 1]))
        {
            initLen++;
        }
        _streamRevealedUtf16 = initLen;
        string initialSlice = partialOrFinalText[..initLen];
        bool doneImmediately = isFinal && (initLen >= partialOrFinalText.Length);

        bool copied = false;
        var copyIcon = new TextBlock
        {
            Text = "📋",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        var copyLabel = new TextBlock
        {
            Text = "复制",
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            Foreground = MakeBrush("#E6EAF5"),
            VerticalAlignment = VerticalAlignment.Center
        };

        var copyContent = new StackPanel { Orientation = Orientation.Horizontal };
        copyContent.Children.Add(copyIcon);
        copyContent.Children.Add(new Border { Width = 4 });
        copyContent.Children.Add(copyLabel);

        var copyBtn = new Border
        {
            Background = MakeBrush("#283047"),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(9, 3, 9, 3),
            Cursor = Cursors.Hand,
            Child = copyContent
        };
        copyBtn.MouseLeftButtonUp += (_, _) =>
        {
            string fullToCopy = _streamLatestFullText;
            SystemTextBridge.CopySensitiveText(fullToCopy, autoClearSeconds: 30);
            if (_streamBodyBox is not null)
            {
                _streamBodyBox.Text = fullToCopy;
                _streamRevealedUtf16 = fullToCopy.Length;
                _streamRevealTimer?.Stop();
                _streamRevealTimer = null;
                if (_streamPulseDot is not null) _streamPulseDot.Visibility = Visibility.Collapsed;
                RepositionActiveWindowAbove(_streamAnchorRect);
            }
            copied = true;
            copyIcon.Text = "✓";
            copyIcon.Foreground = MakeBrush("#34D399");
            copyLabel.Text = "已复制";
            var resetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.3) };
            resetTimer.Tick += (_, _) =>
            {
                resetTimer.Stop();
                if (!copied) return;
                copied = false;
                copyIcon.Text = "📋";
                copyIcon.Foreground = MakeBrush("#E6EAF5");
                copyLabel.Text = "复制";
            };
            resetTimer.Start();
        };

        var closeBtn = new Border
        {
            Background = MakeBrush("#283047"),
            CornerRadius = new CornerRadius(10),
            Width = 20,
            Height = 20,
            Margin = new Thickness(6, 0, 0, 0),
            Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = "✕",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = MakeBrush("#9AA4BA"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        closeBtn.MouseLeftButtonUp += (_, _) => Dismiss();

        var leftHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        leftHeader.Children.Add(new TextBlock
        {
            Text = "原文",
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = MakeBrush("#9AA4BA"),
            VerticalAlignment = VerticalAlignment.Center
        });

        if (!string.IsNullOrWhiteSpace(matchedProfileName))
        {
            leftHeader.Children.Add(new Border
            {
                Margin = new Thickness(6, 0, 0, 0),
                Background = MakeBrush("#1E3A6E"),
                BorderBrush = MakeBrush("#3B82F6"),
                BorderThickness = new Thickness(0.6),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(7, 1.5, 7, 1.5),
                Child = new TextBlock
                {
                    Text = matchedProfileName,
                    FontSize = 10.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = MakeBrush("#DCEAFE"),
                    MaxWidth = 108,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            });
        }

        var pulseDot = new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = MakeBrush("#38BDF8"),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = doneImmediately ? Visibility.Collapsed : Visibility.Visible
        };
        leftHeader.Children.Add(pulseDot);
        _streamPulseDot = pulseDot;

        var rightHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        rightHeader.Children.Add(copyBtn);
        rightHeader.Children.Add(closeBtn);

        var headerGrid = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(leftHeader, Dock.Left);
        DockPanel.SetDock(rightHeader, Dock.Right);
        headerGrid.Children.Add(leftHeader);
        headerGrid.Children.Add(rightHeader);

        var bodyBox = new TextBox
        {
            Text = initialSlice,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = MakeBrush("#F3F6FC"),
            CaretBrush = Brushes.Transparent,
            SelectionBrush = MakeBrush("#3B82F6"),
            FontSize = 14,
            Padding = new Thickness(0),
            MinWidth = string.IsNullOrWhiteSpace(matchedProfileName) ? 196 : 244,
            MaxWidth = 340,
            MaxHeight = 220,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _streamBodyBox = bodyBox;

        var stack = new StackPanel();
        stack.Children.Add(headerGrid);
        stack.Children.Add(new Border
        {
            Height = 1,
            Background = MakeBrush("#2B3246"),
            Margin = new Thickness(0, 8, 0, 8)
        });
        stack.Children.Add(bodyBox);

        var card = CreateCardContainer(stack, new Thickness(14, 11, 14, 12));
        Window win = ShowOverlayWindow(card, clickThrough: false, anchorRect, placementAbove: true);

        InstallDismissHooks(
            onKeyDown: vk =>
            {
                if (vk == Win32Interop.VK_ESCAPE)
                {
                    win.Dispatcher.BeginInvoke(Dismiss);
                    return true;
                }
                return false;
            },
            onOutsideClick: () => win.Dispatcher.BeginInvoke(Dismiss));

        if (!doneImmediately)
        {
            StartStreamRevealTimer();
        }
    }

    private void StartStreamRevealTimer()
    {
        _streamRevealTimer?.Stop();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) => TickStreamReveal();
        _streamRevealTimer = timer;
        timer.Start();
    }

    private void TickStreamReveal()
    {
        if (_streamBodyBox is null || _activeWindow is null)
        {
            _streamRevealTimer?.Stop();
            _streamRevealTimer = null;
            return;
        }

        int total = _streamLatestFullText.Length;
        if (_streamRevealedUtf16 < total)
        {
            int rem = total - _streamRevealedUtf16;
            int step = Math.Max(3, (rem + 4) / 5);
            int next = Math.Min(total, _streamRevealedUtf16 + step);
            if (next < total && next > 0 && char.IsHighSurrogate(_streamLatestFullText[next - 1]))
            {
                next++;
            }
            _streamRevealedUtf16 = next;
            _streamBodyBox.Text = _streamLatestFullText[..next];
            RepositionActiveWindowAbove(_streamAnchorRect);
        }

        if (_streamProducerDone && _streamRevealedUtf16 >= total)
        {
            if (_streamPulseDot is not null) _streamPulseDot.Visibility = Visibility.Collapsed;
            _streamRevealTimer?.Stop();
            _streamRevealTimer = null;
        }
    }

    private void RepositionActiveWindowAbove(Win32Interop.RECT anchorRect)
    {
        if (_activeWindow is null || _activeHwnd == IntPtr.Zero) return;
        _activeWindow.UpdateLayout();

        var centerPt = new Win32Interop.POINT
        {
            X = (anchorRect.Left + anchorRect.Right) / 2,
            Y = (anchorRect.Top + anchorRect.Bottom) / 2
        };
        var (scaleX, scaleY) = Win32Interop.GetMonitorScale(centerPt);
        int physW = Math.Max(40, (int)Math.Ceiling(_activeWindow.ActualWidth * scaleX));
        int physH = Math.Max(30, (int)Math.Ceiling(_activeWindow.ActualHeight * scaleY));
        Win32Interop.RECT work = GetMonitorWorkArea(centerPt);

        int x = centerPt.X - physW / 2;
        int y = anchorRect.Top - physH - 4;
        if (y < work.Top + 6)
        {
            y = anchorRect.Bottom + 4;
        }
        x = Math.Clamp(x, work.Left + 8, Math.Max(work.Left + 8, work.Right - physW - 8));
        y = Math.Clamp(y, work.Top + 8, Math.Max(work.Top + 8, work.Bottom - physH - 8));

        Win32Interop.SetWindowPos(
            _activeHwnd,
            Win32Interop.HWND_TOPMOST,
            x, y, 0, 0,
            Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW);
    }

    public void ShowProfilePicker(
        IReadOnlyList<PassphraseProfile> profiles,
        Guid initialSelectedId,
        Win32Interop.RECT anchorRect,
        Action<PassphraseProfile> onSelect,
        Action onCancel)
    {
        Dismiss();

        _pickerProfiles = profiles;
        _pickerSelectCallback = onSelect;
        _pickerCancelCallback = onCancel;
        _pickerHandled = false;
        int initIdx = 0;
        for (int i = 0; i < profiles.Count; i++)
        {
            if (profiles[i].Id == initialSelectedId)
            {
                initIdx = i;
                break;
            }
        }
        _pickerIndex = initIdx;
        _pickerRowBorders = new List<Border>(profiles.Count);
        _pickerBadges = new List<TextBlock>(profiles.Count);
        _pickerNames = new List<TextBlock>(profiles.Count);
        _pickerArrows = new List<TextBlock>(profiles.Count);

        var root = new StackPanel { Width = 248 };
        var header = new DockPanel { Margin = new Thickness(4, 0, 4, 6), LastChildFill = false };
        var title = new TextBlock
        {
            Text = "选择加密口令分组",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = MakeBrush("#A8B2C8")
        };
        var hint = new TextBlock
        {
            Text = "1-9 / ↑↓ / ↩",
            FontSize = 10.5,
            Foreground = MakeBrush("#78849E")
        };
        DockPanel.SetDock(title, Dock.Left);
        DockPanel.SetDock(hint, Dock.Right);
        header.Children.Add(title);
        header.Children.Add(hint);
        root.Children.Add(header);

        var rowsStack = new StackPanel();
        for (int i = 0; i < profiles.Count; i++)
        {
            int rowIdx = i;
            PassphraseProfile profile = profiles[i];

            var rowGrid = new DockPanel { LastChildFill = true };

            var badgeText = new TextBlock
            {
                Text = i < 9 ? (i + 1).ToString() : "•",
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var badgeBox = new Border
            {
                Width = 19,
                Height = 19,
                CornerRadius = new CornerRadius(5),
                Margin = new Thickness(0, 0, 8, 0),
                Background = MakeBrush("#2B334B"),
                Child = badgeText
            };
            DockPanel.SetDock(badgeBox, Dock.Left);

            var arrowText = new TextBlock
            {
                Text = "↩",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(arrowText, Dock.Right);

            var nameText = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(profile.Name) ? "未命名分组" : profile.Name,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };

            rowGrid.Children.Add(badgeBox);
            rowGrid.Children.Add(arrowText);
            if (profile.EncodingStyle != EncodingStyle.HanziDot)
            {
                var styleTag = new Border
                {
                    Background = MakeBrush("#2B334B"),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(5, 1, 5, 1),
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = profile.EncodingStyle.ShortBadge(),
                        FontSize = 9.5,
                        Foreground = MakeBrush("#CBD5E1")
                    }
                };
                DockPanel.SetDock(styleTag, Dock.Right);
                rowGrid.Children.Add(styleTag);
            }
            rowGrid.Children.Add(nameText);

            var rowBorder = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 1.5, 0, 1.5),
                Cursor = Cursors.Hand,
                Child = rowGrid
            };
            rowBorder.MouseEnter += (_, _) =>
            {
                _pickerIndex = rowIdx;
                UpdatePickerVisuals();
            };
            rowBorder.MouseLeftButtonUp += (_, _) => ConfirmPickerSelection(rowIdx);

            _pickerRowBorders.Add(rowBorder);
            _pickerBadges.Add(badgeText);
            _pickerNames.Add(nameText);
            _pickerArrows.Add(arrowText);
            rowsStack.Children.Add(rowBorder);
        }

        UpdatePickerVisuals();

        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 250,
            Content = rowsStack
        };
        root.Children.Add(scroller);

        var card = CreateCardContainer(root, new Thickness(10, 9, 10, 9));
        Window win = ShowOverlayWindow(card, clickThrough: false, anchorRect, placementAbove: true);

        InstallDismissHooks(
            onKeyDown: vk =>
            {
                if (vk is >= 0x31 and <= 0x39)
                {
                    int target = (int)(vk - 0x31);
                    if (target < profiles.Count)
                    {
                        win.Dispatcher.BeginInvoke(() => ConfirmPickerSelection(target));
                    }
                    return true;
                }
                if (vk is >= 0x61 and <= 0x69)
                {
                    int target = (int)(vk - 0x61);
                    if (target < profiles.Count)
                    {
                        win.Dispatcher.BeginInvoke(() => ConfirmPickerSelection(target));
                    }
                    return true;
                }
                if (vk == Win32Interop.VK_UP)
                {
                    win.Dispatcher.BeginInvoke(() =>
                    {
                        if (_pickerProfiles is null || _pickerProfiles.Count == 0) return;
                        _pickerIndex = (_pickerIndex - 1 + _pickerProfiles.Count) % _pickerProfiles.Count;
                        UpdatePickerVisuals();
                    });
                    return true;
                }
                if (vk == Win32Interop.VK_DOWN)
                {
                    win.Dispatcher.BeginInvoke(() =>
                    {
                        if (_pickerProfiles is null || _pickerProfiles.Count == 0) return;
                        _pickerIndex = (_pickerIndex + 1) % _pickerProfiles.Count;
                        UpdatePickerVisuals();
                    });
                    return true;
                }
                if (vk == Win32Interop.VK_RETURN)
                {
                    win.Dispatcher.BeginInvoke(() => ConfirmPickerSelection(_pickerIndex));
                    return true;
                }
                if (vk == Win32Interop.VK_ESCAPE)
                {
                    win.Dispatcher.BeginInvoke(Dismiss);
                    return true;
                }
                return false;
            },
            onOutsideClick: () => win.Dispatcher.BeginInvoke(Dismiss));
    }

    public void ShowWarning(string message, Win32Interop.RECT? anchorRect)
    {
        Win32Interop.RECT targetRect = anchorRect ?? DefaultCursorRect();
        ShowToast(message, iconText: "⚠", accentHex: "#FBBF24", borderHex: "#66FBBF24", targetRect, durationSeconds: 2.5, pulseIcon: false);
    }

    public void ShowProcessing(string message, Win32Interop.RECT? anchorRect)
    {
        Win32Interop.RECT targetRect = anchorRect ?? DefaultCursorRect();
        ShowToast(message, iconText: "⏳", accentHex: "#38BDF8", borderHex: "#5538BDF8", targetRect, durationSeconds: null, pulseIcon: true);
    }

    public void ShowEncryptedToast(string? profileName, Win32Interop.RECT anchorRect)
    {
        string text = string.IsNullOrWhiteSpace(profileName) ? "已转换" : $"已用「{profileName}」转换";
        ShowToast(text, iconText: "✨", accentHex: "#38BDF8", borderHex: "#4438BDF8", anchorRect, durationSeconds: 1.35, pulseIcon: false);
    }

    private void ShowToast(
        string message,
        string iconText,
        string accentHex,
        string borderHex,
        Win32Interop.RECT anchorRect,
        double? durationSeconds,
        bool pulseIcon)
    {
        Dismiss();

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var iconBlock = new TextBlock
        {
            Text = iconText,
            FontSize = 12,
            Foreground = MakeBrush(accentHex),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };
        if (pulseIcon)
        {
            var pulse = new DoubleAnimation(0.35, 1.0, new Duration(TimeSpan.FromMilliseconds(520)))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            };
            iconBlock.BeginAnimation(UIElement.OpacityProperty, pulse);
        }
        row.Children.Add(iconBlock);
        row.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            Foreground = MakeBrush("#F3F6FC"),
            MaxWidth = 340,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });

        var pill = new Border
        {
            Background = MakeBrush("#E81B1F2E"),
            BorderBrush = MakeBrush(borderHex),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(14, 7, 14, 7),
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 16,
                ShadowDepth = 4,
                Opacity = 0.45
            },
            Child = row
        };

        _ = ShowOverlayWindow(pill, clickThrough: true, anchorRect, placementAbove: false);
        if (durationSeconds.HasValue)
        {
            _autoDismissTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(durationSeconds.Value) };
            _autoDismissTimer.Tick += (_, _) => Dismiss();
            _autoDismissTimer.Start();
        }
    }

    private void UpdatePickerVisuals()
    {
        if (_pickerRowBorders is null || _pickerBadges is null || _pickerNames is null || _pickerArrows is null)
            return;

        for (int i = 0; i < _pickerRowBorders.Count; i++)
        {
            bool selected = i == _pickerIndex;
            _pickerRowBorders[i].Background = selected ? MakeBrush("#2563EB") : Brushes.Transparent;
            _pickerBadges[i].Foreground = selected ? Brushes.White : MakeBrush("#D0D7E6");
            _pickerNames[i].Foreground = selected ? Brushes.White : MakeBrush("#E6EAF5");
            _pickerNames[i].FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            _pickerArrows[i].Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            _pickerArrows[i].Foreground = MakeBrush("#DCEAFE");
        }
    }

    private void ConfirmPickerSelection(int index)
    {
        if (_pickerProfiles is null || index < 0 || index >= _pickerProfiles.Count || _pickerHandled)
            return;

        _pickerHandled = true;
        PassphraseProfile chosen = _pickerProfiles[index];
        var callback = _pickerSelectCallback;
        Dismiss();
        callback?.Invoke(chosen);
    }

    private void ResetPickerState()
    {
        _pickerProfiles = null;
        _pickerRowBorders = null;
        _pickerBadges = null;
        _pickerNames = null;
        _pickerArrows = null;
        _pickerSelectCallback = null;
        _pickerCancelCallback = null;
        _pickerHandled = false;
    }

    private static Border CreateCardContainer(UIElement child, Thickness padding) => new()
    {
        Background = MakeBrush("#F21A1D28"),
        BorderBrush = MakeBrush("#36405C"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Padding = padding,
        Margin = new Thickness(8),
        Effect = new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 18,
            ShadowDepth = 4,
            Opacity = 0.45
        },
        Child = child
    };

    private Window ShowOverlayWindow(UIElement content, bool clickThrough, Win32Interop.RECT anchorRect, bool placementAbove)
    {
        var win = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            Left = -20000,
            Top = -20000,
            Content = content
        };

        win.SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(win).Handle;
            _activeHwnd = hwnd;
            if (clickThrough)
                Win32Interop.MarkClickThrough(hwnd);
            else
                Win32Interop.MarkNoActivate(hwnd);

            HwndSource.FromHwnd(hwnd)?.AddHook(NoActivateWndProc);
        };

        win.Show();
        win.UpdateLayout();

        IntPtr winHwnd = new WindowInteropHelper(win).Handle;
        var centerPt = new Win32Interop.POINT
        {
            X = (anchorRect.Left + anchorRect.Right) / 2,
            Y = (anchorRect.Top + anchorRect.Bottom) / 2
        };
        var (scaleX, scaleY) = Win32Interop.GetMonitorScale(centerPt);
        int physW = Math.Max(40, (int)Math.Ceiling(win.ActualWidth * scaleX));
        int physH = Math.Max(30, (int)Math.Ceiling(win.ActualHeight * scaleY));
        Win32Interop.RECT work = GetMonitorWorkArea(centerPt);

        int x;
        int y;
        if (placementAbove)
        {
            x = centerPt.X - physW / 2;
            y = anchorRect.Top - physH - 4;
            if (y < work.Top + 6)
            {
                y = anchorRect.Bottom + 4;
            }
        }
        else
        {
            // Bottom-center of monitor work area
            x = work.Left + (work.Width - physW) / 2;
            y = work.Bottom - physH - 28;
        }

        x = Math.Clamp(x, work.Left + 8, Math.Max(work.Left + 8, work.Right - physW - 8));
        y = Math.Clamp(y, work.Top + 8, Math.Max(work.Top + 8, work.Bottom - physH - 8));

        Win32Interop.SetWindowPos(
            winHwnd,
            Win32Interop.HWND_TOPMOST,
            x, y, 0, 0,
            Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW);

        _activeWindow = win;
        return win;
    }

    private static IntPtr NoActivateWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Interop.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(Win32Interop.MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    private void InstallDismissHooks(Func<uint, bool> onKeyDown, Action onOutsideClick)
    {
        UninstallHooks();

        IntPtr hMod = Win32Interop.GetModuleHandle(null);
        _keyboardHookProc = (nCode, wParam, lParam) =>
        {
            if (nCode >= 0 && ((int)wParam.ToInt64() == Win32Interop.WM_KEYDOWN || (int)wParam.ToInt64() == Win32Interop.WM_SYSKEYDOWN))
            {
                var kbd = Marshal.PtrToStructure<Win32Interop.KBDLLHOOKSTRUCT>(lParam);
                if (onKeyDown(kbd.vkCode))
                {
                    return new IntPtr(1);
                }
            }
            return Win32Interop.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        };

        _mouseHookProc = (nCode, wParam, lParam) =>
        {
            if (nCode >= 0 && ((int)wParam.ToInt64() == Win32Interop.WM_LBUTTONDOWN || (int)wParam.ToInt64() == Win32Interop.WM_RBUTTONDOWN))
            {
                var ms = Marshal.PtrToStructure<Win32Interop.MSLLHOOKSTRUCT>(lParam);
                if (_activeHwnd != IntPtr.Zero && Win32Interop.GetWindowRect(_activeHwnd, out var rect))
                {
                    if (!rect.Contains(ms.pt))
                    {
                        onOutsideClick();
                    }
                }
            }
            return Win32Interop.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        };

        _keyboardHook = Win32Interop.SetWindowsHookEx(Win32Interop.WH_KEYBOARD_LL, _keyboardHookProc, hMod, 0);
        _mouseHook = Win32Interop.SetWindowsHookEx(Win32Interop.WH_MOUSE_LL, _mouseHookProc, hMod, 0);
    }

    private void UninstallHooks()
    {
        if (_keyboardHook != IntPtr.Zero)
        {
            Win32Interop.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }
        if (_mouseHook != IntPtr.Zero)
        {
            Win32Interop.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
        _keyboardHookProc = null;
        _mouseHookProc = null;
    }

    private static Win32Interop.RECT GetMonitorWorkArea(Win32Interop.POINT pt)
    {
        IntPtr hMon = Win32Interop.MonitorFromPoint(pt, Win32Interop.MONITOR_DEFAULTTONEAREST);
        var mi = new Win32Interop.MONITORINFO { cbSize = Marshal.SizeOf<Win32Interop.MONITORINFO>() };
        if (Win32Interop.GetMonitorInfo(hMon, ref mi))
        {
            return mi.rcWork;
        }
        return new Win32Interop.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };
    }

    private static Win32Interop.RECT DefaultCursorRect()
    {
        if (Win32Interop.GetCursorPos(out var pt))
        {
            return new Win32Interop.RECT { Left = pt.X - 16, Top = pt.Y - 16, Right = pt.X + 16, Bottom = pt.Y + 16 };
        }
        return new Win32Interop.RECT { Left = 800, Top = 500, Right = 832, Bottom = 532 };
    }

    private static Brush MakeBrush(string hex) =>
        (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
}
