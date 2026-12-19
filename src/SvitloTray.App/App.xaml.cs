using System.Windows;
using SvitloTray.App.Tray;
using SvitloTray.Core.Services;
using SvitloTray.Infrastructure.Notifications;
using SvitloTray.Infrastructure.Settings;
using SvitloTray.Infrastructure.Startup;

namespace SvitloTray.App;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private TrayCoordinator? _coordinator;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        NativeMethods.DisablePowerThrottling();

        _singleInstanceMutex = new Mutex(initiallyOwned: true, "SvitloWidget_SingleInstance_Mutex", out var isNewInstance);
        if (!isNewInstance)
        {
            Shutdown();
            return;
        }

        var settingsService = new JsonSettingsService();
        var startupService = new RegistryStartupService();
        var notificationService = new WindowsToastNotificationService();
        var evaluator = new PowerStateEvaluator();
        var renderer = new TrayIconRenderer();

        _coordinator = new TrayCoordinator(
            settingsService,
            startupService,
            notificationService,
            evaluator,
            renderer);

        _coordinator.ExitRequested += (_, _) => Shutdown();
        await _coordinator.StartAsync();
        MemoryTrimmer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _coordinator?.Dispose();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
