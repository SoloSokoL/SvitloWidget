using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using SvitloWidget.Core.Models;

namespace SvitloWidget.App.Tray;

/// <summary>
/// Manages the native Windows 11 system tray icon directly on the taskbar.
/// Supports dragging on the taskbar, hiding in the overflow menu, and Explorer restarts.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const uint TrayIconId = 1;

    private readonly TrayIconRenderer _renderer;
    private readonly HwndSource _messageWindow;
    private readonly uint _taskbarCreatedMessage;

    private IntPtr _currentIconHandle;
    private bool _iconAdded;
    private bool _disposed;
    private PowerStatusSnapshot _latestStatus = PowerStatusSnapshot.Empty("SvitloWidget");
    private ContextMenu? _contextMenu;
    public Func<IEnumerable<(string Name, bool Active, Action Select)>>? Schedules { get; set; }
    private PowerStatusKind _renderedKind;
    private bool _iconVisible = true;

    public TrayIconService(TrayIconRenderer renderer)
    {
        _renderer = renderer;
        _taskbarCreatedMessage = NativeMethods.RegisterWindowMessageW("TaskbarCreated");

        var parameters = new HwndSourceParameters("SvitloWidget_MessageWindow")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0
        };

        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook(WndProc);
    }

    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? ExitRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? DisplayModeToggleRequested;
    public event EventHandler? ResetWidgetPositionRequested;
    public event EventHandler? ResetWidgetSizeRequested;
    public event EventHandler? MoveWidgetRequested;
    public event EventHandler? TaskbarRecreated;

    /// <summary>true while the taskbar widget is shown instead of the notification-area icon (affects the menu only).</summary>
    public bool WidgetModeActive { get; set; }


    private TextBlock? _menuTimer;
    private TextBlock? _menuTitle;
    private System.Windows.Shapes.Ellipse? _menuDot;
    private Border? _menuCard;

    private static SolidColorBrush TintOf(Color c) => new(Color.FromArgb(34, c.R, c.G, c.B));
    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily DigitsFont = new("Bahnschrift SemiBold, Bahnschrift, Segoe UI Semibold, Segoe UI");

    public void SetIconVisible(bool visible)
    {
        _iconVisible = visible;
        if (_disposed)
        {
            return;
        }

        if (visible)
        {
            if (!_iconAdded)
            {
                if (_currentIconHandle != IntPtr.Zero)
                {
                    NativeMethods.DestroyIcon(_currentIconHandle);
                    _currentIconHandle = IntPtr.Zero;
                }

                EnsureIconAdded();
            }
        }
        else if (_iconAdded)
        {
            var data = new NativeMethods.NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
                hWnd = _messageWindow.Handle,
                uID = TrayIconId
            };
            NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_DELETE, ref data);
            _iconAdded = false;
        }
    }

    public void Initialize(PowerStatusSnapshot initialStatus)
    {
        _latestStatus = initialStatus;
        if (_iconVisible)
        {
            EnsureIconAdded();
        }
    }

    public void Update(PowerStatusSnapshot status)
    {
        if (_disposed)
        {
            return;
        }

        _latestStatus = status;
        UpdateMenuHeader();
        if (!_iconVisible)
        {
            return;
        }

        var oldIcon = IntPtr.Zero;
        if (_currentIconHandle == IntPtr.Zero || status.Kind != _renderedKind)
        {
            var newIcon = _renderer.CreateRingIcon(status);
            if (newIcon == IntPtr.Zero)
            {
                return;
            }

            oldIcon = _currentIconHandle;
            _currentIconHandle = newIcon;
            _renderedKind = status.Kind;
        }

        var data = CreateNotifyIconData(status, _currentIconHandle);
        if (_iconAdded)
        {
            NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_MODIFY, ref data);
        }
        else
        {
            EnsureIconAdded();
        }

        if (oldIcon != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(oldIcon);
        }
    }

    private void EnsureIconAdded()
    {
        if (_currentIconHandle == IntPtr.Zero)
        {
            _currentIconHandle = _renderer.CreateRingIcon(_latestStatus);
            _renderedKind = _latestStatus.Kind;
        }

        var data = CreateNotifyIconData(_latestStatus, _currentIconHandle);
        _iconAdded = NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_ADD, ref data);

        if (_iconAdded)
        {
            data.uTimeoutOrVersion = NativeMethods.NOTIFYICON_VERSION_4;
            NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_SETVERSION, ref data);
        }
    }

    private NativeMethods.NOTIFYICONDATAW CreateNotifyIconData(PowerStatusSnapshot status, IntPtr hIcon)
    {
        return new NativeMethods.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
            hWnd = _messageWindow.Handle,
            uID = TrayIconId,
            uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP | NativeMethods.NIF_SHOWTIP,
            uCallbackMessage = NativeMethods.WM_TRAYICON,
            hIcon = hIcon,
            szTip = BuildTooltip(status)
        };
    }

    public static string BuildTooltip(PowerStatusSnapshot status)
    {
        var timerText = status.TimeUntilNextChange.HasValue
            ? FormatCountdown(status.TimeUntilNextChange.Value)
            : null;

        var line1 = $"SvitloWidget • {status.StatusTitle}";
        var line2 = timerText ?? status.StatusDetail ?? (status.Kind == PowerStatusKind.PowerOnFar ? "Відключень не заплановано" : string.Empty);

        var combined = string.IsNullOrWhiteSpace(line2) ? line1 : $"{line1}\n{line2}";
        return combined.Length > 127 ? combined[..127] : combined;
    }

    /// <summary>Text shown instead of a timer when no outage is scheduled (green, nothing ahead).</summary>
    public static string NoTimerText(PowerStatusSnapshot status) =>
        status.Kind == PowerStatusKind.PowerOnFar ? "Відключень не заплановано" : "--:--";

    public static bool IsNoTimer(PowerStatusSnapshot status) => status.TimeUntilNextChange is null;

    public static string FormatCountdown(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours:D2}:{span.Minutes:D2}:{span.Seconds:D2}"
            : $"{span.Minutes:D2}:{span.Seconds:D2}";
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == _taskbarCreatedMessage && _taskbarCreatedMessage != 0)
        {
            _iconAdded = false;
            if (_iconVisible)
            {
                EnsureIconAdded();
            }

            TaskbarRecreated?.Invoke(this, EventArgs.Empty);
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == NativeMethods.WM_TRAYICON)
        {
            var eventId = unchecked((int)(lParam.ToInt64() & 0xFFFF));
            switch (eventId)
            {
                case NativeMethods.WM_LBUTTONUP:
                case NativeMethods.NIN_SELECT:
                case NativeMethods.NIN_KEYSELECT:
                    OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
                    handled = true;
                    break;

                case NativeMethods.WM_RBUTTONUP:
                case NativeMethods.WM_CONTEXTMENU:
                    ShowContextMenu();
                    handled = true;
                    break;
            }
        }

        return IntPtr.Zero;
    }

    public void ShowContextMenu()
    {
        _contextMenu = BuildContextMenu();
        NativeMethods.SetForegroundWindow(_messageWindow.Handle);
        _contextMenu.Placement = PlacementMode.MousePoint;
        _contextMenu.IsOpen = true;
    }

    private ContextMenu BuildContextMenu()
    {
        var styles = MenuStyles.Value;
        var menu = new ContextMenu
        {
            MinWidth = 280,
            FontFamily = UiFont,
            Style = (Style)styles["TrayMenu"]
        };
        ApplyMenuTheme(menu);

        menu.Items.Add(BuildStatusHeader());
        menu.Items.Add(Sep());

        var schedules = Schedules?.Invoke().ToList() ?? [];
        if (schedules.Count > 1)
        {
            foreach (var (name, active, select) in schedules)
                menu.Items.Add(CreateItem(active ? "\uE73E" : "\uE81C", name, select));
            menu.Items.Add(Sep());
        }

        menu.Items.Add(CreateItem("\uE72C", "Оновити графік", () => RefreshRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(CreateItem("\uE713", "Налаштування", () => OpenSettingsRequested?.Invoke(this, EventArgs.Empty)));

        menu.Items.Add(CreateItem(
            "\uE8AB",
            WidgetModeActive ? "Показувати іконку в треї" : "Показувати смужку на панелі задач",
            () => DisplayModeToggleRequested?.Invoke(this, EventArgs.Empty)));

        if (WidgetModeActive)
        {
            menu.Items.Add(CreateItem("\uE7C2", "Перемістити або змінити розмір", () => MoveWidgetRequested?.Invoke(this, EventArgs.Empty)));
            menu.Items.Add(CreateItem("\uE7A7", "Скинути віджет", () =>
            {
                ResetWidgetSizeRequested?.Invoke(this, EventArgs.Empty);
                ResetWidgetPositionRequested?.Invoke(this, EventArgs.Empty);
            }));
        }

        menu.Items.Add(Sep());
        menu.Items.Add(CreateItem("\uE7E8", "Вимкнути програму", () => ExitRequested?.Invoke(this, EventArgs.Empty)));

        return menu;
    }

    private static readonly Lazy<ResourceDictionary> MenuStyles = new(() => new ResourceDictionary
    {
        Source = new Uri("/SvitloWidget;component/Tray/MenuStyles.xaml", UriKind.Relative)
    });

    private static Separator Sep() => new() { Style = (Style)MenuStyles.Value["TraySep"] };

    private static bool IsDarkAppTheme()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void ApplyMenuTheme(ContextMenu menu)
    {
        var dark = IsDarkAppTheme();
        static SolidColorBrush B(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        menu.Resources["MenuBg"] = dark ? B(0x2B, 0x2B, 0x2B) : B(0xFB, 0xFB, 0xFB);
        menu.Resources["MenuFg"] = dark ? B(0xF3, 0xF3, 0xF3) : B(0x1A, 0x1A, 0x1A);
        menu.Resources["MenuHover"] = dark ? B(0x3C, 0x3C, 0x3C) : B(0xEC, 0xEC, 0xEC);
        menu.Resources["MenuBorder"] = dark ? B(0x45, 0x45, 0x45) : B(0xE0, 0xE0, 0xE0);
        menu.Resources["MenuSep"] = dark ? B(0x45, 0x45, 0x45) : B(0xE3, 0xE3, 0xE3);
    }

    private static TextBlock Glyph(string glyph) => new()
    {
        Text = glyph,
        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        FontSize = 15,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private static MenuItem CreateItem(string glyph, string header, Action? onClick)
    {
        var item = new MenuItem
        {
            Header = header,
            Icon = Glyph(glyph),
            Style = (Style)MenuStyles.Value["TrayItem"],
            FontSize = 13
        };

        if (onClick is not null)
        {
            item.Click += (_, _) => onClick();
        }

        return item;
    }

    /// <summary>Readable (not greyed-out) status block at the top of the menu: coloured dot, title, timer and detail.</summary>
    private MenuItem BuildStatusHeader()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 12,
            Height = 12,
            Fill = new SolidColorBrush(StatusPalette.For(_latestStatus)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        _menuDot = dot;
        dot.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1.0, 0.35, TimeSpan.FromMilliseconds(1100))
        {
            AutoReverse = true,
            RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
            EasingFunction = new System.Windows.Media.Animation.SineEase()
        });
        Grid.SetRowSpan(dot, 2);
        grid.Children.Add(dot);

        var title = new TextBlock
        {
            Text = _latestStatus.StatusTitle,
            FontWeight = FontWeights.SemiBold,
            FontSize = 14
        };
        _menuTitle = title;
        Grid.SetColumn(title, 1);
        grid.Children.Add(title);

        var timer = new TextBlock
        {
            Text = _latestStatus.TimeUntilNextChange is { } left ? FormatCountdown(left) : NoTimerText(_latestStatus),
            FontFamily = DigitsFont,
            FontSize = _latestStatus.TimeUntilNextChange is null ? 13 : 20,
            Foreground = new SolidColorBrush(StatusPalette.For(_latestStatus)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(18, 0, 0, 0)
        };
        System.Windows.Documents.Typography.SetNumeralAlignment(timer, FontNumeralAlignment.Tabular);
        _menuTimer = timer;
        Grid.SetColumn(timer, 2);
        Grid.SetRowSpan(timer, 2);
        grid.Children.Add(timer);

        if (!string.IsNullOrWhiteSpace(_latestStatus.StatusDetail))
        {
            var detail = new TextBlock
            {
                Text = _latestStatus.StatusDetail,
                FontSize = 12,
                Opacity = 0.7,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 190,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 2, 0, 0)
            };
            Grid.SetRow(detail, 1);
            Grid.SetColumn(detail, 1);
            grid.Children.Add(detail);
        }

        var card = new Border
        {
            Child = grid,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10, 14, 10),
            Margin = new Thickness(6, 2, 6, 2),
            Background = TintOf(StatusPalette.For(_latestStatus))
        };
        _menuCard = card;

        return new MenuItem
        {
            Header = card,
            Style = (Style)MenuStyles.Value["TrayHeader"]
        };
    }

    /// <summary>Keeps the countdown in an open menu ticking.</summary>
    private void UpdateMenuHeader()
    {
        if (_contextMenu is not { IsOpen: true } || _menuTimer is null)
        {
            return;
        }

        _menuTimer.Text = _latestStatus.TimeUntilNextChange is { } left ? FormatCountdown(left) : NoTimerText(_latestStatus);
        _menuTimer.FontSize = _latestStatus.TimeUntilNextChange is null ? 13 : 20;
        var accent = StatusPalette.For(_latestStatus);
        _menuTimer.Foreground = new SolidColorBrush(accent);
        if (_menuDot is not null)
        {
            _menuDot.Fill = new SolidColorBrush(accent);
        }

        if (_menuCard is not null)
        {
            _menuCard.Background = TintOf(accent);
        }

        if (_menuTitle is not null)
        {
            _menuTitle.Text = _latestStatus.StatusTitle;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_iconAdded)
        {
            var data = new NativeMethods.NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
                hWnd = _messageWindow.Handle,
                uID = TrayIconId
            };
            NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_DELETE, ref data);
            _iconAdded = false;
        }

        if (_currentIconHandle != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_currentIconHandle);
            _currentIconHandle = IntPtr.Zero;
        }

        _messageWindow.RemoveHook(WndProc);
        _messageWindow.Dispose();
    }
}
