using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SvitloTray.Core.Models;

namespace SvitloTray.App.Tray;

/// <summary>
/// Borderless, non-activating strip that sits on the Windows taskbar:
/// a thin progress bar on top (how much time is left) and the countdown timer below it.
/// It can be dragged horizontally along the taskbar; the position is reported via <see cref="OffsetChanged"/>.
/// </summary>
public sealed class TaskbarWidgetWindow : Window
{
    private const double WidthToHeight = 2.1;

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
    private bool _hiddenByState;

    private readonly double _sizeDip;
    private double? _offsetDip;
    private PowerStatusSnapshot _status;
    private bool _lightTheme = true;

    private IntPtr _hwnd;
    private bool _mouseDown;
    private bool _dragging;
    private bool _dragEnabled;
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

    public TaskbarWidgetWindow(double sizeDip, double? offsetDip, PowerStatusSnapshot status)
    {
        _sizeDip = sizeDip;
        _offsetDip = offsetDip;
        _status = status;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        // Almost-transparent (alpha 1) so that the whole rectangle receives mouse clicks.
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        Width = sizeDip * WidthToHeight;
        Height = sizeDip;
        Title = "SvitloWidget";

        // Bahnschrift (DIN-style, ships with Windows 10/11): fixed-width digits, looks like a clock face.
        _text.FontFamily = DigitsFont;
        _text.FontSize = Math.Max(12, sizeDip * 0.44);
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
        Content = _root;

        ApplyVisuals();

        SourceInitialized += (_, _) => OnSourceReady();

        // Send priority + wall-clock based re-arming: the countdown is never starved by rendering/input work
        // (the default Background priority is what made seconds stall) and never drifts.
        _timer = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => Tick();

        // Light 150 ms watchdog: hides/shows the widget natively (no WPF Hide/Show -> no slow re-creation of the layered
        // window) and re-asserts topmost after Win+Tab / Alt+Tab, so the widget returns almost instantly.
        _fastTimer = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(150) };
        _fastTimer.Tick += (_, _) => FastCheck();
    }

    public event EventHandler? Clicked;
    public event EventHandler? ContextMenuRequested;
    public event EventHandler<double>? OffsetChanged;

    /// <summary>Raised when dragging is switched off after the widget was dropped.</summary>
    public event EventHandler? DragModeEnded;

    public bool DragEnabled => _dragEnabled;

    public void SetDragMode(bool enabled)
    {
        _dragEnabled = enabled;
        _dragFrame.BorderBrush = new SolidColorBrush(StatusPalette.For(_status));
        _dragFrame.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        Cursor = enabled ? Cursors.SizeWE : Cursors.Arrow;
    }

    public void Update(PowerStatusSnapshot status)
    {
        _status = status;
        ApplyVisuals();
        if (_dragEnabled)
        {
            _dragFrame.BorderBrush = new SolidColorBrush(StatusPalette.For(_status));
        }
    }

    public void SetOffset(double? offsetDip)
    {
        _offsetDip = offsetDip;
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
        if (_hwnd == IntPtr.Zero || _hiddenByState || _blast is not null || _dragging)
        {
            return;
        }

        if (!NativeMethods.GetWindowRect(_hwnd, out var r))
        {
            return;
        }

        _baseX = r.Left;
        _baseY = r.Top;

        var overlay = new BlastOverlayWindow(
            Width, Height, Scale, (r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2, ShakeFrame, () => { });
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
        _timer.Stop();
        _fastTimer.Stop();
        _blast?.Close();
        Close();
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
        if (tipKey != _lastTipKey || IsMouseOver)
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
            // The long caption must fit the small widget: use a smaller font than for the digits.
            var size = Math.Max(12, _sizeDip * 0.44);
            _text.FontFamily = DigitsFont;
            _text.FontSize = size;
            _text.Text = text;

            _lastText = text;
        }
    }

    private void OnSourceReady()
    {
        _hwnd = new WindowInteropHelper(this).Handle;

        var ex = NativeMethods.GetWindowLongPtrW(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        ex |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        NativeMethods.SetWindowLongPtrW(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(ex));

        _lightTheme = IsLightTaskbarTheme();
        ApplyVisuals();
        Reposition();
        _timer.Start();
        _fastTimer.Start();
    }

    private double Scale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    private int HeightPx => Math.Max(16, (int)Math.Round(_sizeDip * Scale));

    private int WidthPx => Math.Max(32, (int)Math.Round(_sizeDip * WidthToHeight * Scale));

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

        if (_hiddenByState)
        {
            return; // full-screen app in front: FastCheck brings the widget back
        }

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
        if (_hwnd == IntPtr.Zero || _dragging)
        {
            return;
        }

        // Hide above full-screen apps / games / presentations (the taskbar is hidden there too).
        var hide = NativeMethods.SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4;
        if (hide)
        {
            if (!_hiddenByState)
            {
                _hiddenByState = true;
                NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
                Diag.Log($"Widget hidden: notification state = {state}");
            }

            return;
        }

        if (_hiddenByState)
        {
            _hiddenByState = false;
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            Reposition();
            Diag.Log("Widget shown");
        }

        // After Win+Tab / Alt+Tab the shell may drop the topmost flag: put it back at once.
        var ex = NativeMethods.GetWindowLongPtrW(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        if ((ex & NativeMethods.WS_EX_TOPMOST) == 0)
        {
            NativeMethods.SetWindowPos(
                _hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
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

        _baseX = x;
        _baseY = y;

        var placement = $"{x},{y} {w}x{h} taskbar=({tb.Left},{tb.Top},{tb.Right},{tb.Bottom}) scale={scale:0.##} offset={_offsetDip?.ToString() ?? "auto"}";
        if (placement != _lastPlacement)
        {
            _lastPlacement = placement;
            Diag.Log("Widget placed at " + placement + ", visible=" + IsVisible);
        }

        // Re-asserting HWND_TOPMOST keeps the widget above the taskbar after it has been clicked.
        NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, x + _shakeX, y + _shakeY, w, h, NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);
        EnsureAboveTaskbar();
    }

    /// <summary>
    /// Keeps the widget directly above the taskbar, but NOT above popups/menus of other apps:
    /// we only move when the taskbar has risen above us, and then only to just above the taskbar.
    /// </summary>
    private void EnsureAboveTaskbar()
    {
        var taskbar = NativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (taskbar == IntPtr.Zero || _hwnd == IntPtr.Zero)
        {
            return;
        }

        var below = _hwnd;
        for (var i = 0; i < 4000; i++)
        {
            below = NativeMethods.GetWindow(below, NativeMethods.GW_HWNDNEXT);
            if (below == IntPtr.Zero)
            {
                break;
            }

            if (below == taskbar)
            {
                return; // already above the taskbar - leave the z-order alone
            }
        }

        var above = NativeMethods.GetWindow(taskbar, NativeMethods.GW_HWNDPREV);
        NativeMethods.SetWindowPos(
            _hwnd,
            above != IntPtr.Zero ? above : NativeMethods.HWND_TOPMOST,
            0,
            0,
            0,
            0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);

        NativeMethods.GetCursorPos(out _downCursor);
        NativeMethods.GetWindowRect(_hwnd, out var r);
        _downLeft = r.Left;
        _mouseDown = true;
        _dragging = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        if (!_mouseDown || !_dragEnabled)
        {
            return;
        }

        NativeMethods.GetCursorPos(out var p);
        var dx = p.X - _downCursor.X;
        if (!_dragging && Math.Abs(dx) < 4)
        {
            return;
        }

        if (!TryGetTaskbar(out var tb))
        {
            return;
        }

        _dragging = true;
        NativeMethods.GetWindowRect(_hwnd, out var wr);
        var x = Math.Clamp(_downLeft + dx, tb.Left, Math.Max(tb.Left, tb.Right - (wr.Right - wr.Left)));
        NativeMethods.SetWindowPos(
            _hwnd,
            IntPtr.Zero,
            x,
            wr.Top,
            0,
            0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);

        if (!_mouseDown)
        {
            return;
        }

        _mouseDown = false;
        ReleaseMouseCapture();

        if (_dragging)
        {
            _dragging = false;
            if (TryGetTaskbar(out var tb) && NativeMethods.GetWindowRect(_hwnd, out var wr))
            {
                _offsetDip = (wr.Left - tb.Left) / Scale;
                OffsetChanged?.Invoke(this, _offsetDip.Value);
            }

            // One drag, then the widget locks again.
            SetDragMode(false);
            DragModeEnded?.Invoke(this, EventArgs.Empty);
        }
        else if (!_dragEnabled)
        {
            Clicked?.Invoke(this, EventArgs.Empty);
        }

        e.Handled = true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        ContextMenuRequested?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }
}
