using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SvitloWidget.Core.Models;

namespace SvitloWidget.App.Tray;

/// <summary>
/// Borderless, non-activating strip that lives inside the Windows taskbar (a real child window of Shell_TrayWnd):
/// a thin progress bar on top (how much time is left) and the countdown timer below it.
/// With the mouse it can be moved along the taskbar and resized; the result is reported via <see cref="PlacementChanged"/>.
/// Being part of the taskbar, it is shown in Win+Tab / Alt+Tab and is covered by full-screen apps together with
/// the taskbar, without any hiding or z-order chasing on our side.
/// </summary>
public sealed class TaskbarWidgetWindow
{
    private const double WidthToHeight = 2.1;
    private const double MinHeight = 20, MaxHeight = 48, MinWidth = 44, MaxWidth = 200;


    [Flags]
    private enum Zone { Move = 0, Left = 1, Right = 2, Top = 4, Bottom = 8 }

    private static readonly FontFamily DigitsFont = new("Bahnschrift SemiBold, Bahnschrift, Segoe UI");

    private readonly Grid _barGrid = new() { Height = 5, VerticalAlignment = VerticalAlignment.Top };
    private readonly SolidColorBrush _fillBrush = new(Colors.Gray);
    private readonly SolidColorBrush _textBrush = new(Colors.White);
    private readonly Border _fill = new() { CornerRadius = new CornerRadius(2.5) };
    private string? _lastText;
    private string? _lastTipKey;
    private int _tick;
    private string? _lastPlacement;
    private long _lastSecond = long.MinValue;
    private bool _selfClock = true;
    private int _baseX;
    private int _baseY;
    private int _shakeX;
    private int _shakeY;
    private BlastOverlayWindow? _blast;
    private readonly TextBlock _text = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        FontWeight = FontWeights.SemiBold,
        TextAlignment = TextAlignment.Center
    };
    private readonly Grid _root = new() { Margin = new Thickness(3, 4, 3, 1) };
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _fastTimer;
    private readonly Border _surface;
    private HwndSource? _source;
    private IntPtr _taskbar;
    private bool _closed;
    private string? _lastCreateError;
    // A new layered window is black until WPF draws its first frame: keep it off screen until then.
    private const int HiddenX = -10000;
    private bool _revealed;
    private readonly DispatcherTimer _revealTimer;

    private double _sizeDip;
    private double? _widthDip; // null = proportional to the height
    private Zone _zone;
    private double _downWidthDip;
    private double _downHeightDip;
    private double? _downWidthSetting;
    private readonly Grid _grips = new() { Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    private double? _offsetDip;
    private PowerStatusSnapshot _status;
    private bool _lightTheme = true;

    private IntPtr _hwnd;
    private bool _mouseDown;
    private bool _editing; // switched on from the menu; a plain click switches it off
    private bool _dragging;
    private readonly Border _dragFrame = new()
    {
        BorderThickness = new Thickness(1.5),
        CornerRadius = new CornerRadius(6),
        Margin = new Thickness(-2),
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false
    };
    private NativeMethods.POINT _downCursor;
    private int _downLeft;

    private double WidthDip => _widthDip ?? _sizeDip * WidthToHeight;

    public TaskbarWidgetWindow(double sizeDip, double? widthDip, double? offsetDip, PowerStatusSnapshot status)
    {
        _sizeDip = sizeDip;
        _widthDip = widthDip;
        _offsetDip = offsetDip;
        _status = status;

        // Bahnschrift (DIN-style, ships with Windows 10/11): fixed-width digits, looks like a clock face.
        _text.FontFamily = DigitsFont;
        ApplyFontSize();
        System.Windows.Documents.Typography.SetNumeralAlignment(_text, FontNumeralAlignment.Tabular);
        TextOptions.SetTextFormattingMode(_text, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(_text, TextRenderingMode.Grayscale);

        // The bar is always full width: only its colour changes (green 2h+ before the outage -> red at 0).
        _fill.Background = _fillBrush;
        _text.Foreground = _textBrush;
        _barGrid.Children.Add(_fill);

        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.Children.Add(_barGrid);
        _root.Children.Add(_text);
        Grid.SetRow(_text, 1);
        _root.Children.Add(_dragFrame);
        Grid.SetRowSpan(_dragFrame, 2);
        // Small handles on both sides show that the edges can be pulled.
        foreach (var side in new[] { HorizontalAlignment.Left, HorizontalAlignment.Right })
        {
            _grips.Children.Add(new Border
            {
                Width = 3,
                Height = 12,
                CornerRadius = new CornerRadius(1.5),
                Background = _textBrush,
                HorizontalAlignment = side,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        _root.Children.Add(_grips);
        Grid.SetRowSpan(_grips, 2);
        // Almost-transparent (alpha 1) so that the whole rectangle receives mouse clicks.
        _surface = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
            Child = _root
        };
        _surface.MouseLeftButtonDown += OnLeftDown;
        _surface.MouseMove += OnDragMove;
        _surface.MouseLeftButtonUp += OnLeftUp;
        _surface.MouseRightButtonUp += OnRightUp;
        _surface.LostMouseCapture += OnLostCapture;
        _surface.MouseWheel += OnWheel;

        _dragFrame.BorderBrush = _fillBrush;
        ApplyVisuals();

        _revealTimer = new DispatcherTimer(DispatcherPriority.Send);
        _revealTimer.Tick += (_, _) =>
        {
            _revealTimer.Stop();
            _revealed = true;
            Reposition();
        };

        // Send priority + wall-clock based re-arming: the countdown is never starved by rendering/input work
        // (the default Background priority is what made seconds stall) and never drifts.
        _timer = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => Tick();

        // Light 150 ms watchdog: re-creates the widget after an Explorer restart and keeps it above the
        // taskbar's own content.
        _fastTimer = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(150) };
        _fastTimer.Tick += (_, _) => FastCheck();
    }

    public event EventHandler? Clicked;
    public event EventHandler? ContextMenuRequested;
    /// <summary>Position or size changed by the user: offset (null = automatic), width (null = proportional), height.</summary>
    public event EventHandler<(double? Offset, double? Width, double Height)>? PlacementChanged;

    public void Show()
    {
        _lightTheme = IsLightTaskbarTheme();
        ApplyVisuals();
        FastCheck();
        _timer.Start();
        _fastTimer.Start();
    }

    public void Update(PowerStatusSnapshot status)
    {
        _status = status;
        ApplyVisuals();
        _dragFrame.BorderBrush = _fillBrush;
    }

    /// <summary>Shows the frame and allows dragging/resizing until the next plain click.</summary>
    public void BeginEdit()
    {
        _ = NativeMethods.GetAsyncKeyState(0x01); // forget the click on the menu item
        SetEditing(true);
    }

    private void SetEditing(bool editing)
    {
        _editing = editing;
        ShowHandles(editing);
        _surface.Cursor = editing ? Cursors.SizeAll : null;
    }

    public void SetOffset(double? offsetDip)
    {
        _offsetDip = offsetDip;
        Reposition();
    }

    public void ResetSize(double height)
    {
        _widthDip = null;
        _sizeDip = height;
        ApplyFontSize();
        Reposition();
    }

    /// <summary>
    /// true (default): the widget derives the countdown from the wall clock itself, so it keeps ticking even if the
    /// coordinator is busy. false: the countdown is taken from the status as given (demo mode).
    /// </summary>
    public void SetSelfClock(bool enabled)
    {
        _selfClock = enabled;
        RefreshText();
    }

    /// <summary>Explosion rings/sparks around the widget plus a short vibration of the widget itself.</summary>
    public void PlayBlast()
    {
        // The blast is a separate topmost popup: never draw it over a full-screen app, game or presentation.
        if (_hwnd == IntPtr.Zero || _blast is not null || _dragging || IsFullScreenAppRunning())
        {
            return;
        }

        if (!NativeMethods.GetWindowRect(_hwnd, out var r))
        {
            return;
        }

        var overlay = new BlastOverlayWindow(
            WidthDip, _sizeDip, Scale, (r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2, ShakeFrame, () => { });
        _blast = overlay;
        overlay.Closed += (_, _) =>
        {
            if (ReferenceEquals(_blast, overlay))
            {
                _blast = null;
            }

            ResetShake();
        };
        overlay.Show();
    }

    private void ShakeFrame(double t)
    {
        const double duration = 0.8;
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        if (t >= duration)
        {
            if (_shakeX != 0 || _shakeY != 0)
            {
                ResetShake();
            }

            return;
        }

        var decay = Math.Pow(1 - (t / duration), 2);
        var amp = 4.0 * Scale;
        _shakeX = (int)Math.Round(amp * decay * Math.Sin(t * 2 * Math.PI * 24));
        _shakeY = (int)Math.Round(amp * 0.55 * decay * Math.Sin((t * 2 * Math.PI * 33) + 1.3));
        NativeMethods.SetWindowPos(
            _hwnd, IntPtr.Zero, _baseX + _shakeX, _baseY + _shakeY, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);
    }

    private void ResetShake()
    {
        _shakeX = 0;
        _shakeY = 0;
        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                _hwnd, IntPtr.Zero, _baseX, _baseY, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);
        }
    }

    public void Shutdown()
    {
        _closed = true;
        _timer.Stop();
        _fastTimer.Stop();
        _blast?.Close();
        DestroySource();
    }

    private static string FormatTimer(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}:{span.Minutes:D2}:{span.Seconds:D2}"
            : $"{span.Minutes:D2}:{span.Seconds:D2}";
    }

    private static bool IsLightTaskbarTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is not int value || value != 0;
        }
        catch
        {
            return false;
        }
    }

    private void ApplyVisuals()
    {
        _fillBrush.Color = StatusPalette.For(_status);
        _textBrush.Color = _lightTheme ? Color.FromRgb(0x1F, 0x1F, 0x1F) : Colors.White;

        RefreshText();

        // The tooltip text is rebuilt only when the status changes or when the mouse is over the widget.
        var tipKey = $"{_status.Kind}|{_status.StatusTitle}|{_status.NextChangeAt:O}";
        if (tipKey != _lastTipKey || _surface.IsMouseOver)
        {
            _lastTipKey = tipKey;
            _root.ToolTip = TrayIconService.BuildTooltip(_status);
        }
    }

    private TimeSpan? CurrentLeft()
    {
        if (_selfClock && _status.Kind != PowerStatusKind.NoData && _status.NextChangeAt is { } at)
        {
            return at - ClockHelper.WholeSecond(DateTimeOffset.Now);
        }

        return _status.TimeUntilNextChange;
    }

    private void RefreshText()
    {
        var left = CurrentLeft();
        var text = left is { } l
            ? FormatTimer(l)
            : "--:--";
        if (text != _lastText)
        {
            _text.Text = text;

            _lastText = text;
        }
    }

    // Follows the height, but shrinks when the widget is too narrow for "0:00:00".
    private void ApplyFontSize() =>
        _text.FontSize = Math.Max(9, Math.Min(_sizeDip * 0.44, (WidthDip - 6) / 4.2));

    /// <summary>Creates the child window inside the taskbar; true when it was (re)created just now.</summary>
    private bool EnsureCreated()
    {
        var taskbar = NativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (_closed || taskbar == IntPtr.Zero)
        {
            return false;
        }

        if (_source is { IsDisposed: false } && taskbar == _taskbar && NativeMethods.GetParent(_hwnd) == taskbar)
        {
            return false;
        }

        // First run, or Explorer was restarted (the old taskbar took our window with it).
        DestroySource();
        _taskbar = taskbar;
        try
        {
            var parameters = new HwndSourceParameters("SvitloWidget")
            {
                ParentWindow = taskbar,
                WindowStyle = NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE | NativeMethods.WS_CLIPSIBLINGS,
                ExtendedWindowStyle = (int)(NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE),
                UsesPerPixelTransparency = true,
                PositionX = HiddenX,
                Width = WidthPx,
                Height = HeightPx
            };
            _source = new HwndSource(parameters);
            _source.AddHook(WndProc);
            _revealed = false;
            _source.ContentRendered += (_, _) =>
            {
                // Give the render thread a moment to present the frame.
                _revealTimer.Stop();
                _revealTimer.Interval = TimeSpan.FromMilliseconds(100);
                _revealTimer.Start();
            };
            _revealTimer.Interval = TimeSpan.FromMilliseconds(1500); // fallback: never stay hidden
            _revealTimer.Start();
            _source.RootVisual = _surface;
            _hwnd = _source.Handle;
            _lastCreateError = null;
            _lastPlacement = null;
            return true;
        }
        catch (Exception ex)
        {
            DestroySource();
            if (ex.Message != _lastCreateError)
            {
                _lastCreateError = ex.Message;
                Diag.Log("Widget: cannot create inside the taskbar, will retry: " + ex.Message);
            }

            return false;
        }
    }

    private void DestroySource()
    {
        _revealTimer.Stop();
        _hwnd = IntPtr.Zero;
        var source = _source;
        _source = null;
        if (source is { IsDisposed: false })
        {
            source.RootVisual = null;
            source.Dispose();
        }
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // A click on the widget must not move the focus to the taskbar.
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return NativeMethods.MA_NOACTIVATE;
        }

        return IntPtr.Zero;
    }

    private static bool IsFullScreenAppRunning() =>
        NativeMethods.SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4;

    private double Scale
    {
        get
        {
            var dpi = NativeMethods.GetDpiForWindow(_taskbar);
            return dpi == 0 ? 1.0 : dpi / 96.0;
        }
    }

    private int HeightPx => Math.Max(16, (int)Math.Round(_sizeDip * Scale));

    private int WidthPx => Math.Max(32, (int)Math.Round(WidthDip * Scale));

    private void Tick()
    {
        var wall = DateTimeOffset.Now;
        _timer.Interval = ClockHelper.UntilNextSecond(wall);

        // The countdown text is refreshed on every wake-up, independent of the coordinator.
        RefreshText();

        // Heavy work (taskbar lookup, z-order, theme) at most once per second, even if the timer fires twice.
        var second = ClockHelper.WholeSecond(wall).Ticks / TimeSpan.TicksPerSecond;
        if (second == _lastSecond || _dragging)
        {
            return;
        }

        _lastSecond = second;

        if (++_tick % 10 == 0)
        {
            var light = IsLightTaskbarTheme();
            if (light != _lightTheme)
            {
                _lightTheme = light;
                ApplyVisuals();
            }
        }

        Reposition();
    }

    private void FastCheck()
    {
        // A click anywhere else ends the edit mode. Polled: such clicks never reach this window.
        if (_editing && !_mouseDown &&
            (NativeMethods.GetAsyncKeyState(0x01 /* left button */) & 0x8001) != 0 &&
            NativeMethods.GetCursorPos(out var cursor) && NativeMethods.GetWindowRect(_hwnd, out var own) &&
            (cursor.X < own.Left || cursor.X >= own.Right || cursor.Y < own.Top || cursor.Y >= own.Bottom))
        {
            SetEditing(false);
        }

        if (EnsureCreated())
        {
            _dragging = false;
            _mouseDown = false;
            Reposition();
        }

        if (_hwnd != IntPtr.Zero && IsCovered())
        {
            NativeMethods.SetWindowPos(
                _hwnd, NativeMethods.HWND_TOP, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
    }

    /// <summary>
    /// A visible sibling inside the taskbar lies over the widget (on Windows 11 the taskbar's XAML surface can).
    /// Siblings that do not overlap are ignored, so other taskbar widgets and ours never fight for the z-order.
    /// </summary>
    private bool IsCovered()
    {
        if (!NativeMethods.GetWindowRect(_hwnd, out var own))
        {
            return false;
        }

        var above = _hwnd;
        for (var i = 0; i < 100; i++)
        {
            above = NativeMethods.GetWindow(above, NativeMethods.GW_HWNDPREV);
            if (above == IntPtr.Zero)
            {
                break;
            }

            if (NativeMethods.IsWindowVisible(above)
                && NativeMethods.GetWindowRect(above, out var r)
                && r.Left < own.Right && r.Right > own.Left && r.Top < own.Bottom && r.Bottom > own.Top)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Screen pixels to the taskbar's client pixels (a child window is positioned relative to its parent).</summary>
    private NativeMethods.POINT ToTaskbar(int x, int y)
    {
        var point = new NativeMethods.POINT { X = x, Y = y };
        NativeMethods.ScreenToClient(_taskbar, ref point);
        return point;
    }

    private static bool TryGetTaskbar(out NativeMethods.RECT rect)
    {
        rect = default;
        var taskbar = NativeMethods.FindWindowW("Shell_TrayWnd", null);
        return taskbar != IntPtr.Zero && NativeMethods.GetWindowRect(taskbar, out rect);
    }

    private void Reposition()
    {
        if (_hwnd == IntPtr.Zero || _dragging)
        {
            return;
        }

        if (!TryGetTaskbar(out var tb))
        {
            if (_lastPlacement != "no-taskbar")
            {
                _lastPlacement = "no-taskbar";
                Diag.Log("Widget: Shell_TrayWnd not found, cannot position.");
            }

            return;
        }

        var scale = Scale;
        var w = WidthPx;
        var h = HeightPx;
        int x;

        if (_offsetDip is { } offset)
        {
            x = tb.Left + (int)Math.Round(offset * scale);
        }
        else
        {
            // Default: just left of the notification area.
            var taskbar = NativeMethods.FindWindowW("Shell_TrayWnd", null);
            var notify = NativeMethods.FindWindowExW(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            if (notify != IntPtr.Zero && NativeMethods.GetWindowRect(notify, out var nr) && nr.Right > nr.Left)
            {
                x = nr.Left - w - (int)Math.Round(8 * scale);
            }
            else
            {
                x = tb.Right - w - (int)Math.Round(300 * scale);
            }
        }

        x = Math.Clamp(x, tb.Left, Math.Max(tb.Left, tb.Right - w));
        var y = tb.Top + ((tb.Bottom - tb.Top) - h) / 2;

        var client = ToTaskbar(x, y);
        _baseX = client.X;
        _baseY = client.Y;

        var placement = $"{x},{y} {w}x{h} taskbar=({tb.Left},{tb.Top},{tb.Right},{tb.Bottom}) scale={scale:0.##} offset={_offsetDip?.ToString() ?? "auto"}";
        if (placement != _lastPlacement)
        {
            _lastPlacement = placement;
            Diag.Log("Widget placed at " + placement + ", visible=" + NativeMethods.IsWindowVisible(_hwnd));
        }

        NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, _revealed ? _baseX + _shakeX : HiddenX, _baseY + _shakeY, w, h, NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);
    }

    private void ShowHandles(bool visible) =>
        _dragFrame.Visibility = _grips.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private Zone HitZone(Point p)
    {
        var zone = Zone.Move;
        var side = Math.Min(10, _surface.ActualWidth / 4);
        var edge = Math.Min(7, _surface.ActualHeight / 4);
        if (p.X <= side) zone |= Zone.Left;
        else if (p.X >= _surface.ActualWidth - side) zone |= Zone.Right;
        if (p.Y <= edge) zone |= Zone.Top;
        else if (p.Y >= _surface.ActualHeight - edge) zone |= Zone.Bottom;
        return zone;
    }

    private static Cursor CursorFor(Zone zone) => zone switch
    {
        Zone.Left or Zone.Right => Cursors.SizeWE,
        Zone.Top or Zone.Bottom => Cursors.SizeNS,
        Zone.Left | Zone.Top or Zone.Right | Zone.Bottom => Cursors.SizeNWSE,
        Zone.Right | Zone.Top or Zone.Left | Zone.Bottom => Cursors.SizeNESW,
        _ => Cursors.SizeAll
    };

    private void OnLeftDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;

        NativeMethods.GetCursorPos(out _downCursor);
        NativeMethods.GetWindowRect(_hwnd, out var r);
        _downLeft = r.Left;
        _downWidthDip = WidthDip;
        _downHeightDip = _sizeDip;
        _downWidthSetting = _widthDip;
        _zone = HitZone(e.GetPosition(_surface));
        _mouseDown = true;
        _dragging = false;
        _surface.CaptureMouse();
    }

    private void OnDragMove(object sender, MouseEventArgs e)
    {
        if (!_mouseDown)
        {
            if (_editing)
            {
                _surface.Cursor = CursorFor(HitZone(e.GetPosition(_surface)));
            }

            return;
        }

        NativeMethods.GetCursorPos(out var p);
        var dx = p.X - _downCursor.X;
        var dy = p.Y - _downCursor.Y;
        if (!_dragging && Math.Abs(dx) < 4 && Math.Abs(dy) < 4)
        {
            return;
        }

        if (!_editing || !TryGetTaskbar(out var tb))
        {
            return;
        }

        _dragging = true;
        var scale = Scale;

        // The widget stays vertically centred, so one pulled pixel changes the height by two.
        if (_zone.HasFlag(Zone.Top) || _zone.HasFlag(Zone.Bottom))
        {
            var grow = (_zone.HasFlag(Zone.Top) ? -dy : dy) * 2 / scale;
            _widthDip = _downWidthDip; // pulling the height must not change the width
            _sizeDip = Math.Clamp(_downHeightDip + grow, MinHeight, MaxHeight);
        }

        if (_zone.HasFlag(Zone.Left) || _zone.HasFlag(Zone.Right))
        {
            var grow = (_zone.HasFlag(Zone.Left) ? -dx : dx) / scale;
            _widthDip = Math.Clamp(_downWidthDip + grow, MinWidth, MaxWidth);
        }

        ApplyFontSize();

        // Pulling the left edge keeps the right edge in place.
        var x = _zone == Zone.Move ? _downLeft + dx
            : _zone.HasFlag(Zone.Left) ? _downLeft + (int)Math.Round((_downWidthDip - WidthDip) * scale)
            : _downLeft;
        var w = WidthPx;
        var h = HeightPx;
        x = Math.Clamp(x, tb.Left, Math.Max(tb.Left, tb.Right - w));
        var client = ToTaskbar(x, tb.Top + ((tb.Bottom - tb.Top) - h) / 2);
        _baseX = client.X;
        _baseY = client.Y;
        NativeMethods.SetWindowPos(
            _hwnd, IntPtr.Zero, client.X, client.Y, w, h,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_editing || _mouseDown || e.Delta == 0)
        {
            return;
        }

        var oldWidth = WidthDip;
        var height = Math.Clamp(_sizeDip + (Math.Sign(e.Delta) * 2), MinHeight, MaxHeight);
        if (_widthDip is { } width)
        {
            _widthDip = Math.Clamp(width * height / _sizeDip, MinWidth, MaxWidth);
        }

        _sizeDip = height;
        if (_offsetDip is { } offset)
        {
            _offsetDip = offset - ((WidthDip - oldWidth) / 2); // grow around the centre
        }

        ApplyFontSize();
        Reposition();
        PlacementChanged?.Invoke(this, (_offsetDip, _widthDip, _sizeDip));
        e.Handled = true;
    }

    private void OnLeftUp(object sender, MouseButtonEventArgs e)
    {
        if (!_mouseDown)
        {
            return;
        }

        _mouseDown = false;
        _surface.ReleaseMouseCapture();

        if (_dragging)
        {
            _dragging = false;
            SetEditing(false); // released after moving/resizing: done
            if (TryGetTaskbar(out var tb) && NativeMethods.GetWindowRect(_hwnd, out var wr))
            {
                _offsetDip = (wr.Left - tb.Left) / Scale;
                PlacementChanged?.Invoke(this, (_offsetDip, _widthDip, _sizeDip));
            }
        }
        else if (_editing)
        {
            SetEditing(false);
        }
        else
        {
            Clicked?.Invoke(this, EventArgs.Empty);
        }

        e.Handled = true;
    }

    private void OnLostCapture(object sender, MouseEventArgs e)
    {
        // Capture taken away in the middle of a drag (Win+Tab, a system dialog): drop the drag.
        if (_mouseDown)
        {
            _mouseDown = false;
            _dragging = false;
            _sizeDip = _downHeightDip; // an interrupted resize is not saved: go back
            _widthDip = _downWidthSetting;
            ApplyFontSize();
            SetEditing(false);
            Reposition();
        }
    }

    private void OnRightUp(object sender, MouseButtonEventArgs e)
    {
        SetEditing(false);
        ContextMenuRequested?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }
}
