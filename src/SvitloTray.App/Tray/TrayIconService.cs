using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using SvitloTray.Core.Models;

namespace SvitloTray.App.Tray;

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
    public event EventHandler<MockScenario>? QuickScenarioSelected;
    public event EventHandler? DisplayModeToggleRequested;
    public event EventHandler? ResetWidgetPositionRequested;
    public event EventHandler? DragModeToggleRequested;

    /// <summary>true while the taskbar widget is shown instead of the notification-area icon (affects the menu only).</summary>
    public bool WidgetModeActive { get; set; }

    /// <summary>true while the widget can be dragged (changes the menu item text).</summary>
    public bool DragModeActive { get; set; }

    private TextBlock? _menuTimer;
    private TextBlock? _menuTitle;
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
        var line2 = timerText ?? status.StatusDetail ?? string.Empty;

        var combined = string.IsNullOrWhiteSpace(line2) ? line1 : $"{line1}\n{line2}";
        return combined.Length > 127 ? combined[..127] : combined;
    }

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
        var menu = new ContextMenu
        {
            MinWidth = 300,
            FontFamily = UiFont,
            Padding = new Thickness(4),
            HasDropShadow = true
        };

        menu.Items.Add(BuildStatusHeader());
        menu.Items.Add(new Separator());

        menu.Items.Add(CreateItem("\uE72C", "Оновити графік зараз", () => RefreshRequested?.Invoke(this, EventArgs.Empty)));

        var testMenu = CreateItem("\uE945", "Тестовий режим", null);
        AddScenarioItem(testMenu, "Світло є (далеко)", MockScenario.PowerOnFar);
        AddScenarioItem(testMenu, "Відключення наближається", MockScenario.OutageApproaching);
        AddScenarioItem(testMenu, "Світла немає", MockScenario.PowerOff);
        AddScenarioItem(testMenu, "Аварійне відключення", MockScenario.EmergencyOutage);
        AddScenarioItem(testMenu, "Демо-цикл (усі стани)", MockScenario.AcceleratedDemoCycle);
        menu.Items.Add(testMenu);

        menu.Items.Add(new Separator());

        menu.Items.Add(CreateItem("\uE713", "Налаштування", () => OpenSettingsRequested?.Invoke(this, EventArgs.Empty)));

        menu.Items.Add(CreateItem(
            "\uE8AB",
            WidgetModeActive ? "Показувати іконку в треї" : "Показувати смужку на панелі задач",
            () => DisplayModeToggleRequested?.Invoke(this, EventArgs.Empty)));

        if (WidgetModeActive)
        {
            menu.Items.Add(CreateItem(
                DragModeActive ? "\uE73E" : "\uE7C2",
                DragModeActive ? "Закріпити віджет" : "Перетягнути віджет",
                () => DragModeToggleRequested?.Invoke(this, EventArgs.Empty)));
            menu.Items.Add(CreateItem("\uE7A7", "Скинути положення віджета", () => ResetWidgetPositionRequested?.Invoke(this, EventArgs.Empty)));
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(CreateItem("\uE711", "Вийти", () => ExitRequested?.Invoke(this, EventArgs.Empty)));

        return menu;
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
            Padding = new Thickness(6, 8, 10, 8),
            FontSize = 13
        };

        if (onClick is not null)
        {
            item.Click += (_, _) => onClick();
        }

        return item;
    }

    private static Color StatusAccent(PowerStatusKind kind) => kind switch
    {
        PowerStatusKind.PowerOnFar => Color.FromRgb(0x16, 0xA3, 0x4A),
        PowerStatusKind.OutageApproaching => Color.FromRgb(0xEA, 0xB3, 0x08),
        PowerStatusKind.PowerOff or PowerStatusKind.OutageImminent => Color.FromRgb(0xDC, 0x26, 0x26),
        PowerStatusKind.EmergencyOutage => Color.FromRgb(0xEA, 0x58, 0x0C),
        _ => Color.FromRgb(0x6B, 0x72, 0x80)
    };

    /// <summary>Readable (not greyed-out) status block at the top of the menu: coloured dot, title, timer and detail.</summary>
    private MenuItem BuildStatusHeader()
    {
        var grid = new Grid { Margin = new Thickness(6, 4, 6, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = new SolidColorBrush(StatusAccent(_latestStatus.Kind)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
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
            Text = _latestStatus.TimeUntilNextChange is { } left ? FormatCountdown(left) : "--:--",
            FontFamily = DigitsFont,
            FontSize = 17,
            Foreground = new SolidColorBrush(StatusAccent(_latestStatus.Kind)),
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
                Margin = new Thickness(0, 2, 0, 0)
            };
            Grid.SetRow(detail, 1);
            Grid.SetColumn(detail, 1);
            Grid.SetColumnSpan(detail, 2);
            grid.Children.Add(detail);
        }

        return new MenuItem
        {
            Header = grid,
            IsHitTestVisible = false,
            Focusable = false
        };
    }

    /// <summary>Keeps the countdown in an open menu ticking.</summary>
    private void UpdateMenuHeader()
    {
        if (_contextMenu is not { IsOpen: true } || _menuTimer is null)
        {
            return;
        }

        _menuTimer.Text = _latestStatus.TimeUntilNextChange is { } left ? FormatCountdown(left) : "--:--";
        _menuTimer.Foreground = new SolidColorBrush(StatusAccent(_latestStatus.Kind));
        if (_menuTitle is not null)
        {
            _menuTitle.Text = _latestStatus.StatusTitle;
        }
    }

    private void AddScenarioItem(MenuItem parent, string title, MockScenario scenario)
    {
        var item = new MenuItem { Header = title, Padding = new Thickness(6, 7, 10, 7), FontSize = 13 };
        item.Click += (_, _) => QuickScenarioSelected?.Invoke(this, scenario);
        parent.Items.Add(item);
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
