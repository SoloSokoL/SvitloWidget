using System.Windows;
using SvitloWidget.App.Tray;
using SvitloWidget.Core.Services;
using SvitloWidget.Infrastructure.Notifications;
using SvitloWidget.Infrastructure.Settings;
using SvitloWidget.Infrastructure.Startup;

namespace SvitloWidget.App;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private TrayCoordinator? _coordinator;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        NativeMethods.DisablePowerThrottling();

        DispatcherUnhandledException += (_, args) =>
        {
            Diag.Log("UI exception: " + args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Diag.Log("Fatal exception: " + args.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Diag.Log("Task exception: " + args.Exception);
            args.SetObserved();
        };
        Diag.Log($"Start v{System.Reflection.Assembly.GetExecutingAssembly().GetName().Version}, OS {Environment.OSVersion.Version}");

        // After an auto-update the old process may still be shutting down: wait for it instead of quitting.
        _singleInstanceMutex = new Mutex(initiallyOwned: false, "SvitloWidget_SingleInstance_Mutex");
        var restarted = e.Args.Contains("--restarted");
        var isNewInstance = false;
        try
        {
            isNewInstance = _singleInstanceMutex.WaitOne(restarted ? TimeSpan.FromSeconds(15) : TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            isNewInstance = true;
        }

        if (!isNewInstance)
        {
            Diag.Log("Another instance is already running - exiting.");
            Shutdown();
            return;
        }

        // No Direct3D device and GPU buffers: saves a good part of the process memory, and a strip that redraws
        // once a second costs next to nothing on the CPU. Must be set before the first window is created.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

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
        try
        {
            await _coordinator.StartAsync();
        }
        catch (Exception ex)
        {
            Diag.Log("StartAsync failed: " + ex);
            Shutdown(1); // do not linger as a window-less process holding the single-instance mutex
            return;
        }

        MemoryTrimmer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _coordinator?.Dispose();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
