using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SvitloWidget.Core.Models;

namespace SvitloWidget.App.Tray;

/// <summary>
/// Renders a thin circular outline with a simple symbol inside (lightning bolt / "!" / "?")
/// as a Win32 HICON, DPI-aware via GetSystemMetrics.
/// </summary>
public sealed class TrayIconRenderer
{
    private static readonly Color GreenColor = Color.FromRgb(0x16, 0xA3, 0x4A);
    private static readonly Color YellowColor = Color.FromRgb(0xEA, 0xB3, 0x08);
    private static readonly Color RedColor = Color.FromRgb(0xDC, 0x26, 0x26);
    private static readonly Color EmergencyColor = Color.FromRgb(0xEA, 0x58, 0x0C);
    private static readonly Color GrayColor = Color.FromRgb(0x6B, 0x72, 0x80);

    public IntPtr CreateRingIcon(PowerStatusSnapshot status, bool useLargeTaskbarIcon = false)
    {
        var metric = useLargeTaskbarIcon ? NativeMethods.SM_CXICON : NativeMethods.SM_CXSMICON;
        var size = Math.Clamp(NativeMethods.GetSystemMetrics(metric), 16, 64);
        return CreateHIconFromBitmap(RenderBitmap(status, size));
    }

    /// <summary>Renders the ring at an exact pixel size (used by the taskbar widget).</summary>
    public BitmapSource RenderBitmap(PowerStatusSnapshot status, int size)
    {
        var color = GetStatusColor(status.Kind);
        var brush = new SolidColorBrush(color);
        brush.Freeze();

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var stroke = size <= 20 ? 1.0 : (size <= 28 ? 1.25 : size * 0.05);
            var center = new Point(size / 2.0, size / 2.0);
            var radius = (size / 2.0) - (stroke / 2.0) - 0.5;

            var ringPen = new Pen(brush, stroke);
            if (status.Kind == PowerStatusKind.EmergencyOutage)
            {
                ringPen.DashStyle = new DashStyle([2.0, 1.5], 0);
            }
            ringPen.Freeze();
            dc.DrawEllipse(null, ringPen, center, radius, radius);

            switch (status.Kind)
            {
                case PowerStatusKind.EmergencyOutage:
                    DrawExclamation(dc, brush, size);
                    break;

                case PowerStatusKind.NoData:
                    DrawQuestionMark(dc, brush, size);
                    break;

                case PowerStatusKind.PowerOff:
                {
                    var dim = new SolidColorBrush(Color.FromArgb(130, color.R, color.G, color.B));
                    dim.Freeze();
                    dc.DrawGeometry(dim, null, CreateBolt(size));

                    var slashPen = new Pen(brush, Math.Max(1.0, size * 0.07))
                    {
                        StartLineCap = PenLineCap.Round,
                        EndLineCap = PenLineCap.Round
                    };
                    slashPen.Freeze();
                    dc.DrawLine(slashPen, new Point(size * 0.27, size * 0.27), new Point(size * 0.73, size * 0.73));
                    break;
                }

                default:
                    dc.DrawGeometry(brush, null, CreateBolt(size));
                    break;
            }
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static StreamGeometry CreateBolt(double s)
    {
        Point P(double x, double y) => new(s * x, s * y);

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(P(0.58, 0.15), isFilled: true, isClosed: true);
            ctx.PolyLineTo(
                new[] { P(0.27, 0.55), P(0.46, 0.55), P(0.40, 0.86), P(0.73, 0.43), P(0.54, 0.43) },
                isStroked: true,
                isSmoothJoin: false);
        }

        geometry.Freeze();
        return geometry;
    }

    private static void DrawExclamation(DrawingContext dc, Brush brush, double s)
    {
        var w = Math.Max(1.8, s * 0.11);
        var cx = s / 2.0;
        dc.DrawRoundedRectangle(brush, null, new Rect(cx - w / 2, s * 0.27, w, s * 0.30), w / 2, w / 2);
        dc.DrawEllipse(brush, null, new Point(cx, s * 0.69), w * 0.62, w * 0.62);
    }

    private static readonly Typeface QuestionTypeface =
        new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private static void DrawQuestionMark(DrawingContext dc, Brush brush, double s)
    {
        var text = new FormattedText(
            "?",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            QuestionTypeface,
            s * 0.55,
            brush,
            1.0);
        dc.DrawText(text, new Point((s - text.Width) / 2.0, (s - text.Height) / 2.0));
    }

    private static Color GetStatusColor(PowerStatusKind kind) => kind switch
    {
        PowerStatusKind.PowerOnFar => GreenColor,
        PowerStatusKind.OutageApproaching => YellowColor,
        PowerStatusKind.PowerOff or PowerStatusKind.OutageImminent => RedColor,
        PowerStatusKind.EmergencyOutage => EmergencyColor,
        _ => GrayColor
    };

    private static IntPtr CreateHIconFromBitmap(BitmapSource bitmap)
    {
        var width = bitmap.PixelWidth;
        var height = bitmap.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[height * stride];
        bitmap.CopyPixels(pixels, stride, 0);

        var header = new NativeMethods.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = NativeMethods.DIB_RGB_COLORS
        };

        var colorBitmap = NativeMethods.CreateDIBSection(
            IntPtr.Zero,
            ref header,
            NativeMethods.DIB_RGB_COLORS,
            out var bitsPtr,
            IntPtr.Zero,
            0);

        if (colorBitmap == IntPtr.Zero || bitsPtr == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        Marshal.Copy(pixels, 0, bitsPtr, pixels.Length);
        var maskBitmap = NativeMethods.CreateBitmap(width, height, 1, 1, IntPtr.Zero);

        try
        {
            var iconInfo = new NativeMethods.ICONINFO
            {
                fIcon = true,
                hbmColor = colorBitmap,
                hbmMask = maskBitmap
            };

            return NativeMethods.CreateIconIndirect(ref iconInfo);
        }
        finally
        {
            NativeMethods.DeleteObject(colorBitmap);
            if (maskBitmap != IntPtr.Zero)
            {
                NativeMethods.DeleteObject(maskBitmap);
            }
        }
    }
}
