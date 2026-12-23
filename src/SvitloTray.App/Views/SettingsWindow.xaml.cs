using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SvitloTray.App.ViewModels;

namespace SvitloTray.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;
    private bool _allowClose;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        ShowInTaskbar = false;
        _viewModel = viewModel;
        viewModel.Saved += OnSaved;

        // Laid out off screen, then moved to the centre once the height (SizeToContent) is known: no visible jump.
        ContentRendered += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Left + (area.Width - ActualWidth) / 2;
            Top = area.Top + Math.Max(0, (area.Height - ActualHeight) / 2);
        };

        // Drop-down popups live in their own window: give them the same (opaque) colour as this window.
        Loaded += (_, _) =>
        {
            if (Background is SolidColorBrush { Color.A: 255 } bg)
            {
                Resources["PopupBg"] = bg;
            }
            else if (Foreground is SolidColorBrush { Color: var fg } && (fg.R + fg.G + fg.B) / 3 > 140)
            {
                Resources["PopupBg"] = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B)); // dark theme fallback
            }
        };
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                PlayEntranceAnimation();
            }
        };
    }

    /// <summary>Cascade: each block fades in and slides up slightly, one after another.</summary>
    private void PlayEntranceAnimation()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        for (var i = 0; i < RootPanel.Children.Count; i++)
        {
            if (RootPanel.Children[i] is not UIElement element)
            {
                continue;
            }

            var shift = new TranslateTransform(0, 16);
            element.RenderTransform = shift;
            element.Opacity = 0;
            var delay = TimeSpan.FromMilliseconds(35 * i);

            element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = delay });
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(340))
            {
                BeginTime = delay,
                EasingFunction = ease
            });
        }
    }

    public event EventHandler? ExitRequested;

    private int _statusClicks;
    private DateTime _lastStatusClick;

    /// <summary>Hidden switch: 5 quick clicks on the "Світло є" panel reveal the test mode under "Джерело даних".</summary>
    private void OnStatusPanelClicked(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var now = DateTime.UtcNow;
        _statusClicks = now - _lastStatusClick > TimeSpan.FromSeconds(2) ? 1 : _statusClicks + 1;
        _lastStatusClick = now;
        if (_statusClicks >= 5)
        {
            _statusClicks = 0;
            _viewModel.UnlockDemo();
        }
    }

    /// <summary>
    /// Hovering a half-visible item at the edge of the drop-down focuses it, which scrolls the list by itself.
    /// While the mouse is over the item the list must stay where it is.
    /// </summary>
    private void OnItemRequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        if (sender is System.Windows.Controls.ComboBoxItem { IsMouseOver: true })
        {
            e.Handled = true;
        }
    }

    private void OnSaved(object? sender, EventArgs e) => Hide();

    protected override void OnClosed(EventArgs e)
    {
        // The view model outlives the window: drop the handler so the closed window can be collected.
        _viewModel.Saved -= OnSaved;
        base.OnClosed(e);
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);

        // The window has no taskbar button, so a minimized window would sit on the desktop. Hide it instead.
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
            Hide();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private void OnExitClicked(object sender, RoutedEventArgs e)
    {
        ExitRequested?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Subtracts a constant from a width (popup keeps the width of its combo box minus the shadow margin).</summary>
public sealed class SubtractConverter : IValueConverter
{
    public double Amount { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double d ? Math.Max(0, d - Amount) : 0d;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
