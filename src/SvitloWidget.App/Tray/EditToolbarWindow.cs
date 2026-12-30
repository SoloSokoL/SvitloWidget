using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace SvitloWidget.App.Tray;

/// <summary>Floating hint and buttons shown above the widget while it is being moved or resized.</summary>
internal sealed class EditToolbarWindow : Window
{
    public event Action? Smaller, Bigger, Reset, Cancel, Done;

    public EditToolbarWindow(bool light)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Left = -10000; // placed by PlaceAbove once the size is known

        var fg = light ? Brushes.Black : Brushes.White;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        Add(buttons, "−", "Зменшити", () => Smaller?.Invoke());
        Add(buttons, "+", "Збільшити", () => Bigger?.Invoke());
        Add(buttons, "Скинути", "Стандартні розмір і місце", () => Reset?.Invoke());
        Add(buttons, "Скасувати", "Повернути як було", () => Cancel?.Invoke());
        Add(buttons, "✓ Готово", "Зберегти", () => Done?.Invoke());

        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = "Тягніть смужку, щоб перемістити. Краї змінюють ширину.",
            Foreground = fg,
            Margin = new Thickness(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Center
        });
        panel.Children.Add(buttons);
        Content = new Border
        {
            Background = new SolidColorBrush(light ? Color.FromRgb(0xFB, 0xFB, 0xFB) : Color.FromRgb(0x2B, 0x2B, 0x2B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x80, 0x80, 0x80)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12),
            Child = panel
        };
    }

    private static void Add(Panel panel, string text, string tip, Action click)
    {
        var button = new Button
        {
            Content = text,
            ToolTip = tip,
            MinWidth = 36,
            MinHeight = 32,
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(3, 0, 3, 0),
            Focusable = false
        };
        button.Click += (_, _) => click();
        panel.Children.Add(button);
    }

    /// <summary>All rectangles are in screen pixels.</summary>
    public void PlaceAbove(NativeMethods.RECT widget, NativeMethods.RECT taskbar, double scale)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var own))
        {
            return;
        }

        var w = own.Right - own.Left;
        var h = own.Bottom - own.Top;
        var gap = (int)Math.Round(8 * scale);
        var x = Math.Clamp((widget.Left + widget.Right - w) / 2, taskbar.Left, Math.Max(taskbar.Left, taskbar.Right - w));
        var y = taskbar.Top - h - gap;
        if (y < 0)
        {
            y = taskbar.Bottom + gap; // taskbar at the top of the screen
        }

        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        ex |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        NativeMethods.SetWindowLongPtrW(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(ex));
    }
}
