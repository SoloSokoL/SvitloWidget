using System.ComponentModel;
using System.Windows;
using SvitloTray.App.ViewModels;

namespace SvitloTray.App.Views;

public partial class SettingsWindow : Window
{
    private bool _allowClose;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        ShowInTaskbar = false;
        viewModel.Saved += (_, _) => Hide();
    }

    public event EventHandler? ExitRequested;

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
