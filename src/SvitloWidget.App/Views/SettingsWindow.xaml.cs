using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SvitloWidget.App.Tray;
using SvitloWidget.App.ViewModels;

namespace SvitloWidget.App.Views;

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
        viewModel.PropertyChanged += OnPlaceChanged;
        // The view model outlives the window: unsubscribe so the closed window can be collected.
        Closed += (_, _) => viewModel.PropertyChanged -= OnPlaceChanged;
        MaxHeight = Math.Min(MaxHeight, SystemParameters.WorkArea.Height);
        foreach (UIElement element in RootPanel.Children)
        {
            element.Opacity = 0; // the entrance animation starts once the window is on screen
        }

        // Cloaked (rendered but invisible) until it is centred, so it never appears at a wrong place.
        SourceInitialized += (_, _) =>
        {
            SetCloak(true);
            MoveToCursorMonitor(center: false); // first move: the window picks up that monitor's DPI
        };
        ContentRendered += (_, _) =>
        {
            MoveToCursorMonitor(center: true);
            SetCloak(false);
            PlayEntranceAnimation();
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
    }

    private void SetCloak(bool cloaked)
    {
        var value = cloaked ? 1 : 0;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 13 /* DWMWA_CLOAK */, ref value, sizeof(int));
    }

    /// <summary>Works in physical pixels, so different scaling on several monitors cannot shift the window.</summary>
    private void MoveToCursorMonitor(bool center)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.GetCursorPos(out var cursor);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromPoint(cursor, 2 /* nearest */), ref info) ||
            !NativeMethods.GetWindowRect(hwnd, out var r))
        {
            return;
        }

        var work = info.Work;
        var x = center ? work.Left + Math.Max(0, (work.Right - work.Left - (r.Right - r.Left)) / 2) : work.Left;
        var y = center ? work.Top + Math.Max(0, (work.Bottom - work.Top - (r.Bottom - r.Top)) / 2) : work.Top;
        NativeMethods.SetWindowPos(
            hwnd, IntPtr.Zero, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeMethods.RECT Monitor;
        public NativeMethods.RECT Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativeMethods.POINT point, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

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

    private void OnPlaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SettingsViewModel.SelectedProfile)) return;
        var shift = new TranslateTransform();
        PlacePanel.RenderTransform = shift;
        var time = TimeSpan.FromMilliseconds(260);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        PlacePanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time));
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(24, 0, time) { EasingFunction = ease });
    }

    private static ProfileItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as ProfileItem;

    private static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (Find<T>(child) is { } deeper) return deeper;
        }

        return null;
    }

    private void OnRenameClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem { Parent: System.Windows.Controls.ContextMenu { PlacementTarget: { } card } } ||
            Find<System.Windows.Controls.TextBox>(card) is not { } box) return;
        box.Visibility = Visibility.Visible;
        // Focus after the menu has closed, otherwise it takes the focus back.
        Dispatcher.BeginInvoke(() => { box.Focus(); box.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OnRenameDone(object sender, RoutedEventArgs e) => ((UIElement)sender).Visibility = Visibility.Collapsed;

    private void OnRenameKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        ((System.Windows.Controls.TextBox)sender).MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next));
        e.Handled = true;
    }

    private void OnChangePlaceClicked(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        _viewModel.SelectedProfile = item;
        PlaceTab.IsSelected = true;
        ShowEditor(true);
    }

    private void OnEditorDone(object sender, RoutedEventArgs e) => ShowEditor(false);

    private void ShowEditor(bool editing)
    {
        PlacePanel.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        var shown = editing ? (UIElement)Editor : PlacePanel;
        Editor.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        shown.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
    }

    private void OnRemoveClicked(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) _viewModel.RemoveProfileCommand.Execute(item);
    }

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
