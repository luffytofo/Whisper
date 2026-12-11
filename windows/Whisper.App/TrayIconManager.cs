using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Whisper.Core;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;

namespace Whisper.App;

/// <summary>
/// Pure Win32 <c>Shell_NotifyIconW</c> tray icon + sleek dark WPF context popup menu
/// (zero WinForms dependency).
/// </summary>
public sealed class TrayIconManager : IDisposable
{
    private const uint CallbackMsg = 0x8001; // WM_APP + 1
    private const uint TrayIconId = 1;

    private HwndSource? _hwndSource;
    private IntPtr _hIcon = IntPtr.Zero;
    private Win32Interop.NOTIFYICONDATAW _nid;
    private bool _added;
    private Window? _menuWindow;

    public event Action<int>? OpenSettingsRequested;
    public event Action? QuitRequested;

    public void Initialize()
    {
        var parameters = new HwndSourceParameters("WhisperTraySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ExtendedWindowStyle = Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_NOACTIVATE
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);

        _hIcon = LoadExeSmallIcon();
        _nid = new Win32Interop.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.NOTIFYICONDATAW>(),
            hWnd = _hwndSource.Handle,
            uID = TrayIconId,
            uFlags = Win32Interop.NIF_MESSAGE | Win32Interop.NIF_ICON | Win32Interop.NIF_TIP,
            uCallbackMessage = CallbackMsg,
            hIcon = _hIcon,
            szTip = $"Whisper · 快捷键 {AppSettings.Shared.HotKeyDisplayString}"
        };

        _added = Win32Interop.Shell_NotifyIconW(Win32Interop.NIM_ADD, ref _nid);
    }

    public void UpdateTooltip()
    {
        if (!_added) return;
        _nid.szTip = $"Whisper · 快捷键 {AppSettings.Shared.HotKeyDisplayString}";
        Win32Interop.Shell_NotifyIconW(Win32Interop.NIM_MODIFY, ref _nid);
    }

    public void Dispose()
    {
        CloseMenu();
        if (_added)
        {
            Win32Interop.Shell_NotifyIconW(Win32Interop.NIM_DELETE, ref _nid);
            _added = false;
        }
        if (_hIcon != IntPtr.Zero)
        {
            Win32Interop.DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if ((uint)msg == CallbackMsg)
        {
            int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == Win32Interop.WM_LBUTTONUP)
            {
                OpenSettingsRequested?.Invoke(0);
                handled = true;
            }
            else if (mouseMsg is Win32Interop.WM_RBUTTONUP or Win32Interop.WM_CONTEXTMENU)
            {
                ShowContextMenu();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private void CloseMenu()
    {
        if (_menuWindow is not null)
        {
            var win = _menuWindow;
            _menuWindow = null;
            win.Close();
        }
    }

    private void ShowContextMenu()
    {
        CloseMenu();

        var settings = AppSettings.Shared;
        var root = new StackPanel { MinWidth = 228 };

        root.Children.Add(new TextBlock
        {
            Text = $"● 运行中 · {settings.HotKeyDisplayString}",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = MakeBrush("#34D399"),
            Margin = new Thickness(10, 6, 10, 6)
        });

        if (settings.Profiles.Count > 1)
        {
            root.Children.Add(MakeDivider());
            root.Children.Add(new TextBlock
            {
                Text = "默认发送分组",
                FontSize = 10.5,
                Foreground = MakeBrush("#7B859D"),
                Margin = new Thickness(10, 4, 10, 2)
            });

            for (int i = 0; i < settings.Profiles.Count && i < 6; i++)
            {
                PassphraseProfile p = settings.Profiles[i];
                bool isSel = p.Id == settings.SelectedProfileId;
                string label = $"{(isSel ? "✓ " : "    ")}{(string.IsNullOrWhiteSpace(p.Name) ? "未命名分组" : p.Name)}";
                root.Children.Add(MakeMenuItem(label, isSel ? "#DCEAFE" : "#E6EAF5", () =>
                {
                    settings.SelectProfile(p.Id);
                    CloseMenu();
                }));
            }
        }

        root.Children.Add(MakeDivider());
        root.Children.Add(MakeMenuItem("通用设置...", "#E6EAF5", () =>
        {
            CloseMenu();
            OpenSettingsRequested?.Invoke(0);
        }));
        root.Children.Add(MakeMenuItem("口令分组管理...", "#E6EAF5", () =>
        {
            CloseMenu();
            OpenSettingsRequested?.Invoke(1);
        }));
        root.Children.Add(MakeMenuItem("打开试炼场...", "#E6EAF5", () =>
        {
            CloseMenu();
            OpenSettingsRequested?.Invoke(2);
        }));

        UpdateState updState = UpdateManager.Shared.State;
        string updLabel = updState.Kind switch
        {
            UpdateStateKind.Available when updState.Release is not null => $"✨ 发现新版本 v{updState.Release.Version} · 点击更新",
            UpdateStateKind.Downloading when updState.Release is not null => $"正在下载 v{updState.Release.Version} ({(int)(updState.Progress * 100)}%)...",
            UpdateStateKind.Installing when updState.Release is not null => $"正在安装 v{updState.Release.Version}...",
            UpdateStateKind.Checking => "正在检查更新...",
            _ => $"检查更新 (v{UpdateManager.Shared.CurrentVersion})..."
        };
        string updColor = updState.Kind == UpdateStateKind.Available ? "#60A5FA" : "#E6EAF5";
        root.Children.Add(MakeMenuItem(updLabel, updColor, () =>
        {
            CloseMenu();
            OpenSettingsRequested?.Invoke(0);
            UpdateState st = UpdateManager.Shared.State;
            if (st.Kind == UpdateStateKind.Available && st.Release is not null)
                _ = UpdateManager.Shared.DownloadAndInstallAsync(st.Release);
            else
                _ = UpdateManager.Shared.CheckForUpdatesAsync(silent: false);
        }));

        root.Children.Add(MakeDivider());
        root.Children.Add(MakeMenuItem("退出 Whisper", "#FCA5A5", () =>
        {
            CloseMenu();
            QuitRequested?.Invoke();
        }));

        var card = new Border
        {
            Background = MakeBrush("#F71B1E2A"),
            BorderBrush = MakeBrush("#343D57"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(5, 5, 5, 5),
            Margin = new Thickness(6),
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 16,
                ShadowDepth = 4,
                Opacity = 0.5
            },
            Child = root
        };

        var win = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false,
            Topmost = true,
            Left = -20000,
            Top = -20000,
            Content = card
        };
        win.Deactivated += (_, _) => CloseMenu();
        win.Show();
        win.UpdateLayout();

        Win32Interop.GetCursorPos(out var cursor);
        IntPtr hMon = Win32Interop.MonitorFromPoint(cursor, Win32Interop.MONITOR_DEFAULTTONEAREST);
        var mi = new Win32Interop.MONITORINFO { cbSize = Marshal.SizeOf<Win32Interop.MONITORINFO>() };
        Win32Interop.RECT work = Win32Interop.GetMonitorInfo(hMon, ref mi)
            ? mi.rcWork
            : new Win32Interop.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };

        var (scaleX, scaleY) = Win32Interop.GetMonitorScale(cursor);
        int physW = (int)Math.Ceiling(win.ActualWidth * scaleX);
        int physH = (int)Math.Ceiling(win.ActualHeight * scaleY);

        int x = Math.Clamp(cursor.X - physW / 2, work.Left + 8, Math.Max(work.Left + 8, work.Right - physW - 8));
        int y = cursor.Y - physH - 6;
        if (y < work.Top + 8) y = cursor.Y + 6;
        y = Math.Clamp(y, work.Top + 8, Math.Max(work.Top + 8, work.Bottom - physH - 8));

        IntPtr menuHwnd = new WindowInteropHelper(win).Handle;
        Win32Interop.SetWindowPos(menuHwnd, Win32Interop.HWND_TOPMOST, x, y, 0, 0, Win32Interop.SWP_NOSIZE | Win32Interop.SWP_SHOWWINDOW);
        Win32Interop.SetForegroundWindow(menuHwnd);
        win.Activate();

        _menuWindow = win;
    }

    private static Border MakeDivider() => new()
    {
        Height = 1,
        Background = MakeBrush("#2B3246"),
        Margin = new Thickness(6, 4, 6, 4)
    };

    private static Border MakeMenuItem(string text, string fgHex, Action onClick)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 12.5,
            Foreground = MakeBrush(fgHex),
            VerticalAlignment = VerticalAlignment.Center
        };
        var row = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 10, 6),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Child = label
        };
        row.MouseEnter += (_, _) => row.Background = MakeBrush("#2563EB");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) => onClick();
        return row;
    }

    private static IntPtr LoadExeSmallIcon()
    {
        string? exePath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            IntPtr[] smallIcons = new IntPtr[1];
            uint count = Win32Interop.ExtractIconExW(exePath, 0, null, smallIcons, 1);
            if (count > 0 && smallIcons[0] != IntPtr.Zero)
            {
                return smallIcons[0];
            }
        }
        return IntPtr.Zero;
    }

    private static Brush MakeBrush(string hex) =>
        (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
}
