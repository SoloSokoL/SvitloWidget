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

    private readonly Grid _barGrid = new() { Height = 5, VerticalAlignment = VerticalAlignment.Top };
    private readonly ColumnDefinition _fillColumn = new();
    private readonly ColumnDefinition _restColumn = new();
    private readonly Border _track = new() { CornerRadius = new CornerRadius(2.5) };
    private readonly Border _fill = new() { CornerRadius = new CornerRadius(2.5) };
    private readonly TextBlock _text = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        FontWeight = FontWeights.SemiBold,
        TextAlignment = TextAlignment.Center
    };
    private readonly Grid _root = new() { Margin = new Thickness(3, 4, 3, 1) };
    private readonly DispatcherTimer _timer;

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
        _text.FontFamily = new FontFamily("Bahnschrift SemiBold, Bahnschrift, Segoe UI");
        _text.FontSize = Math.Max(12, sizeDip * 0.44);
        System.Windows.Documents.Typography.SetNumeralAlignment(_text, FontNumeralAlignment.Tabular);
        TextOptions.SetTextFormattingMode(_text, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(_text, TextRenderingMode.Grayscale);

        _barGrid.ColumnDefinitions.Add(_fillColumn);
        _barGrid.ColumnDefinitions.Add(_restColumn);
        _barGrid.Children.Add(_track);
        Grid.SetColumnSpan(_track, 2);
        _barGrid.Children.Add(_fill);
        Grid.SetColumn(_fill, 0);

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

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Tick();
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
        _dragFrame.BorderBrush = new SolidColorBrush(StatusColor(_status.Kind));
        _dragFrame.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        Cursor = enabled ? Cursors.SizeWE : Cursors.Arrow;
    }

    public void Update(PowerStatusSnapshot status)
    {
        _status = status;
        ApplyVisuals();
        if (_dragEnabled)
        {
            _dragFrame.BorderBrush = new SolidColorBrush(StatusColor(_status.Kind));
        }
    }

    public void SetOffset(double? offsetDip)
    {
        _offsetDip = offsetDip;
        Reposition();
    }

    public void Shutdown()
    {
        _timer.Stop();
        Close();
    }

    private static Color StatusColor(PowerStatusKind kind) => kind switch
    {
        PowerStatusKind.PowerOnFar => Color.FromRgb(0x16, 0xA3, 0x4A),
        PowerStatusKind.OutageApproaching => Color.FromRgb(0xEA, 0xB3, 0x08),
        PowerStatusKind.PowerOff or PowerStatusKind.OutageImminent => Color.FromRgb(0xDC, 0x26, 0x26),
        PowerStatusKind.EmergencyOutage => Color.FromRgb(0xEA, 0x58, 0x0C),
        _ => Color.FromRgb(0x6B, 0x72, 0x80)
    };

    private static Color Blend(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + ((b.R - a.R) * t)),
        (byte)(a.G + ((b.G - a.G) * t)),
        (byte)(a.B + ((b.B - a.B) * t)));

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
        var accent = StatusColor(_status.Kind);
        var top = Blend(accent, Colors.White, 0.22);
        _fill.Background = new LinearGradientBrush(top, accent, 90);
        _track.Background = new SolidColorBrush(_lightTheme
            ? Color.FromArgb(70, 110, 110, 110)
            : Color.FromArgb(95, 200, 200, 200));

        var progress = _status.Kind == PowerStatusKind.NoData ? 0.0 : Math.Clamp(_status.RingProgress, 0.0, 1.0);
        _fillColumn.Width = new GridLength(progress, GridUnitType.Star);
        _restColumn.Width = new GridLength(1.0 - progress, GridUnitType.Star);

        _text.Foreground = new SolidColorBrush(_lightTheme ? Color.FromRgb(0x1F, 0x1F, 0x1F) : Colors.White);
        _text.Text = _status.TimeUntilNextChange is { } left ? FormatTimer(left) : "--:--";

        _root.ToolTip = TrayIconService.BuildTooltip(_status);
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
    }

    private double Scale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    private int HeightPx => Math.Max(16, (int)Math.Round(_sizeDip * Scale));

    private int WidthPx => Math.Max(32, (int)Math.Round(_sizeDip * WidthToHeight * Scale));

    private void Tick()
    {
        if (_dragging)
        {
            return;
        }

        // Hide above full-screen apps / games / presentations (the taskbar is hidden there too).
        var hide = NativeMethods.SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4;
        if (hide)
        {
            if (IsVisible)
            {
                Hide();
            }

            return;
        }

        if (!IsVisible)
        {
            Show();
        }

        var light = IsLightTaskbarTheme();
        if (light != _lightTheme)
        {
            _lightTheme = light;
            ApplyVisuals();
        }

        Reposition();
    }

    private static bool TryGetTaskbar(out NativeMethods.RECT rect)
    {
        rect = default;
        var taskbar = NativeMethods.FindWindowW("Shell_TrayWnd", null);
        return taskbar != IntPtr.Zero && NativeMethods.GetWindowRect(taskbar, out rect);
    }

    private void Reposition()
    {
        if (_hwnd == IntPtr.Zero || _dragging || !TryGetTaskbar(out var tb))
        {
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

        // Re-asserting HWND_TOPMOST keeps the widget above the taskbar after it has been clicked.
        NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);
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
