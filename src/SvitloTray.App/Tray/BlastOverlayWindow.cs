using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace SvitloTray.App.Tray;

/// <summary>
/// Click-through transparent window drawn around the widget for ~1 s: hot flash, two shock-wave rings and sparks.
/// It is created per explosion and closed afterwards (no resident memory). The caller gets a per-frame callback
/// (seconds since start) which the widget uses for the vibration.
/// </summary>
internal sealed class BlastOverlayWindow : Window
{
    public const double Duration = 1.0;

    private sealed class Spark
    {
        public double X0;
        public double Y0;
        public double Vx;
        public double Vy;
        public double Life;
        public double Len;
        public Rectangle Shape = null!;
    }

    private readonly Canvas _canvas = new();
    private readonly double _w;
    private readonly double _h;
    private readonly double _widgetW;
    private readonly double _widgetH;
    private readonly double _scale;
    private readonly int _centerXpx;
    private readonly int _centerYpx;
    private readonly Ellipse _flash = new() { IsHitTestVisible = false };
    private readonly Ellipse[] _rings = new Ellipse[2];
    private readonly List<Spark> _sparks = [];
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = new();
    private readonly Action<double>? _onFrame;
    private readonly Action? _onDone;
    private bool _finished;

    public BlastOverlayWindow(
        double widgetW, double widgetH, double scale, int centerXpx, int centerYpx, Action<double>? onFrame, Action? onDone)
    {
        _widgetW = widgetW;
        _widgetH = widgetH;
        _scale = scale;
        _centerXpx = centerXpx;
        _centerYpx = centerYpx;
        _onFrame = onFrame;
        _onDone = onDone;

        var pad = Math.Max(48, widgetH * 1.5);
        _w = widgetW + (2 * pad);
        _h = widgetH + (2 * pad);

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        IsHitTestVisible = false;
        Width = _w;
        Height = _h;
        Title = "SvitloWidget Blast";

        _canvas.Width = _w;
        _canvas.Height = _h;
        _canvas.ClipToBounds = true;
        Content = _canvas;

        var flashBrush = new RadialGradientBrush();
        flashBrush.GradientStops.Add(new GradientStop(Color.FromArgb(255, 255, 255, 255), 0.0));
        flashBrush.GradientStops.Add(new GradientStop(Color.FromArgb(235, 255, 176, 32), 0.35));
        flashBrush.GradientStops.Add(new GradientStop(Color.FromArgb(170, 220, 38, 38), 0.7));
        flashBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 220, 38, 38), 1.0));
        flashBrush.Freeze();
        _flash.Fill = flashBrush;
        _canvas.Children.Add(_flash);

        var ringColors = new[] { Color.FromRgb(0xFF, 0x7A, 0x18), Color.FromRgb(0xDC, 0x26, 0x26) };
        for (var i = 0; i < _rings.Length; i++)
        {
            _rings[i] = new Ellipse
            {
                Stroke = new SolidColorBrush(ringColors[i]),
                StrokeThickness = 3,
                Opacity = 0,
                IsHitTestVisible = false
            };
            _canvas.Children.Add(_rings[i]);
        }

        var rnd = new Random();
        var palette = new[]
        {
            Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xFF, 0xE0, 0x66), Color.FromRgb(0xFF, 0x9F, 0x1C),
            Color.FromRgb(0xFF, 0x5A, 0x1F), Color.FromRgb(0xDC, 0x26, 0x26)
        };

        for (var i = 0; i < 24; i++)
        {
            var angle = rnd.NextDouble() * Math.PI * 2;
            var speed = 70 + (rnd.NextDouble() * 120);
            var len = 6 + (rnd.NextDouble() * 6);
            var spark = new Spark
            {
                X0 = (_w / 2) + ((rnd.NextDouble() - 0.5) * widgetW * 0.8),
                Y0 = (_h / 2) + ((rnd.NextDouble() - 0.5) * widgetH * 0.6),
                Vx = Math.Cos(angle) * speed,
                Vy = Math.Sin(angle) * speed,
                Life = 0.55 + (rnd.NextDouble() * 0.4),
                Len = len,
                Shape = new Rectangle
                {
                    Width = len,
                    Height = 2.2,
                    RadiusX = 1,
                    RadiusY = 1,
                    Fill = new SolidColorBrush(palette[rnd.Next(palette.Length)]),
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = new RotateTransform(angle * 180 / Math.PI),
                    IsHitTestVisible = false
                }
            };
            _sparks.Add(spark);
            _canvas.Children.Add(spark.Shape);
        }

        _timer.Tick += (_, _) => Frame();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        ex |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT;
        NativeMethods.SetWindowLongPtrW(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(ex));

        var wPx = (int)Math.Round(_w * _scale);
        var hPx = (int)Math.Round(_h * _scale);
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            _centerXpx - (wPx / 2),
            _centerYpx - (hPx / 2),
            wPx,
            hPx,
            NativeMethods.SWP_NOACTIVATE);

        _clock.Start();
        Frame();
        _timer.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        base.OnClosed(e);
    }

    private void Frame()
    {
        if (_finished)
        {
            return;
        }

        var t = _clock.Elapsed.TotalSeconds;
        _onFrame?.Invoke(t);

        if (t >= Duration)
        {
            _finished = true;
            _timer.Stop();
            _onDone?.Invoke();
            Close();
            return;
        }

        var cx = _w / 2;
        var cy = _h / 2;

        // Hot flash (first 0.4 s).
        if (t < 0.4)
        {
            var k = t / 0.4;
            var fw = _widgetW * (0.9 + (1.4 * k));
            var fh = _widgetH * (1.2 + (2.2 * k));
            _flash.Width = fw;
            _flash.Height = fh;
            Canvas.SetLeft(_flash, cx - (fw / 2));
            Canvas.SetTop(_flash, cy - (fh / 2));
            _flash.Opacity = Math.Pow(1 - k, 1.5) * 0.95;
        }
        else
        {
            _flash.Opacity = 0;
        }

        // Two expanding shock-wave rings.
        for (var i = 0; i < _rings.Length; i++)
        {
            var local = t - (i * 0.1);
            var ring = _rings[i];
            if (local <= 0)
            {
                continue;
            }

            var k = Math.Clamp(local / 0.7, 0, 1);
            var e = 1 - Math.Pow(1 - k, 3);
            var rw = (_widgetW * 0.9) + (((_w * 0.98) - (_widgetW * 0.9)) * e);
            var rh = (_widgetH * 0.9) + (((_h * 0.98) - (_widgetH * 0.9)) * e);
            ring.Width = rw;
            ring.Height = rh;
            ring.StrokeThickness = 0.5 + (3.5 * (1 - e));
            ring.Opacity = 1 - k;
            Canvas.SetLeft(ring, cx - (rw / 2));
            Canvas.SetTop(ring, cy - (rh / 2));
        }

        // Sparks: fast start, drag, slight gravity, fade out.
        var drag = (1 - Math.Exp(-3 * t)) / 3;
        foreach (var s in _sparks)
        {
            var life = Math.Min(1.0, t / s.Life);
            var x = s.X0 + (s.Vx * drag);
            var y = s.Y0 + (s.Vy * drag) + (45 * t * t);
            s.Shape.Width = Math.Max(1, s.Len * (1 - (0.5 * life)));
            s.Shape.Opacity = 1 - life;
            Canvas.SetLeft(s.Shape, x - (s.Len / 2));
            Canvas.SetTop(s.Shape, y - 1.1);
        }
    }
}
