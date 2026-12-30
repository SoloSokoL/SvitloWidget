using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using SvitloWidget.App.Tray;
using SvitloWidget.App.ViewModels;
using SvitloWidget.App.Views;
using SvitloWidget.Core.Models;
using SvitloWidget.Core.Providers;
using SvitloWidget.Core.Services;
using SvitloWidget.Infrastructure.Notifications;
using SvitloWidget.Infrastructure.Settings;
using SvitloWidget.Infrastructure.Startup;
using SvitloWidget.Infrastructure.Updates;

namespace SvitloWidget.App;

/// <summary>
/// Coordinates schedule polling, state evaluation, system tray icon updates, toast notifications, and auto-updates.
/// </summary>
public sealed class TrayCoordinator : IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly IStartupService _startupService;
    private readonly INotificationService _notificationService;
    private readonly IPowerStateEvaluator _evaluator;
    private readonly TrayIconService _tray;
    private readonly TrayIconRenderer _renderer;
    private readonly LvivOblenergoScheduleProvider _lvivProvider;
    private readonly Dictionary<string, RegionalJsonScheduleProvider> _regionProviders = new();
    private readonly IAppUpdateService _updateService;
    private readonly HttpClient _httpClient;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _updateTimer;

    private PowerStatusSnapshot _currentStatus = PowerStatusSnapshot.Empty("SvitloWidget");
    private SettingsWindow? _settingsWindow;
    private SettingsViewModel? _settingsViewModel;
    private bool _hasEvaluatedOnce;
    private bool _suppressSettingsRefresh;
    private TaskbarWidgetWindow? _widget;
    private ScheduleSnapshot? _lastSchedule;
    private string? _scheduleKey; // source + queue that _lastSchedule belongs to
    private Task? _fetchTask;
    private DateTimeOffset _nextFetchCheck = DateTimeOffset.MinValue;
    private int _generation;
    private bool _suppressWarningToast = true;
    private string _appliedKey = string.Empty; // source + queue last applied from the settings
    private long _warningsFor;
    private readonly HashSet<int> _firedWarnings = [];

    // Test mode (looping 8 h -> 0 animation).
    private bool _demoActive;
    private TimeSpan _demoFrame;
    private readonly Stopwatch _demoClock = new();
    private int _demoCycle;
    private bool _demoBlasted;
    private long _demoLastSlowUpdate;

    public TrayCoordinator(
        ISettingsService settingsService,
        IStartupService startupService,
        INotificationService notificationService,
        IPowerStateEvaluator evaluator,
        TrayIconRenderer renderer)
    {
        _settingsService = settingsService;
        _startupService = startupService;
        _notificationService = notificationService;
        _evaluator = evaluator;

        _renderer = renderer;

        // Short-lived pooled connections: an idle keep-alive socket + buffers would stay resident for hours otherwise.
        _httpClient = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            MaxConnectionsPerServer = 2
        })
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        var appVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1";
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"SvitloWidget/{appVersion}");

        _lvivProvider = new LvivOblenergoScheduleProvider(
            _httpClient,
            () => _settingsService.Current.LvivQueueGroup,
            () => TimeSpan.FromSeconds(Math.Clamp(_settingsService.Current.RefreshIntervalSeconds, 30, 3600)));
        _updateService = new GitHubAutoUpdateService(_httpClient);

        _tray = new TrayIconService(renderer);
        _tray.DisplayModeToggleRequested += (_, _) =>
        {
            var current = _settingsService.Current;
            current.ShowTaskbarWidget = !current.ShowTaskbarWidget;
            _settingsService.Save(current);
        };
        _tray.ResetWidgetPositionRequested += (_, _) =>
        {
            var current = _settingsService.Current;
            current.WidgetOffsetX = null;
            SaveWithoutRefresh(current);
            _widget?.SetOffset(null);
        };
        _tray.ResetWidgetSizeRequested += (_, _) =>
        {
            var current = _settingsService.Current;
            current.WidgetWidthDip = null;
            current.WidgetSizeDip = new AppSettings().WidgetSizeDip;
            SaveWithoutRefresh(current);
            _widget?.ResetSize(current.WidgetSizeDip);
        };
        _tray.MoveWidgetRequested += (_, _) => _widget?.BeginEdit();
        _tray.OpenSettingsRequested += (_, _) => ShowSettings();
        _tray.ExitRequested += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);
        _tray.RefreshRequested += async (_, _) =>
        {
            InvalidateProviders();
            try
            {
                InvalidateSchedule();
                await RefreshAsync();
            }
            catch
            {
                // async void: never let it crash the app.
            }
        };

        _settingsService.SettingsChanged += async (_, _) =>
        {
            if (_suppressSettingsRefresh)
            {
                return;
            }

            try
            {
                ApplyUpdateSetting(checkNow: true);
                ApplyDisplayMode();
                _suppressWarningToast = true;
                // Settings are saved on every change: download again only when the source or queue changed.
                if (_appliedKey != CurrentScheduleKey())
                {
                    _appliedKey = CurrentScheduleKey();
                    InvalidateSchedule();
                }

                await RefreshAsync();
            }
            catch
            {
                // async void: an exception here would crash the whole app.
            }
        };

        // Send priority: the 1-second clock must never wait behind rendering/input (default Background priority did).
        _timer = new DispatcherTimer(DispatcherPriority.Send)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _timer.Tick += async (_, _) =>
        {
            try
            {
                await RefreshAsync();
            }
            catch
            {
                // A failed tick must never stop the clock; the next tick is already armed.
            }
        };

        _updateTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromHours(4)
        };
        _updateTimer.Tick += async (_, _) => await CheckForUpdatesAsync();
    }

    public event EventHandler? ExitRequested;

    public async Task StartAsync()
    {
        _settingsViewModel = new SettingsViewModel(_settingsService, _startupService, _currentStatus);
        _settingsViewModel.Preview = FetchPlaceAsync;
        _tray.Schedules = () => _settingsService.Current.Profiles.Select((p, i) =>
            (p.Name, i == _settingsService.Current.ActiveProfile, (Action)(() =>
            {
                var s = _settingsService.Current;
                (s.ActiveProfile, s.SourceId, s.LvivQueueGroup) = (i, p.SourceId, p.Group);
                s.WarningMinutes = [.. p.WarningMinutes ?? s.WarningMinutes];
                s.RefreshIntervalSeconds = p.RefreshIntervalSeconds ?? s.RefreshIntervalSeconds;
                s.NotifyOnScheduleChange = p.NotifyOnScheduleChange ?? s.NotifyOnScheduleChange;
                _settingsService.Save(s);
                _settingsViewModel.LoadFromSettings();
                if (_settingsWindow is not null) _ = _settingsViewModel.LoadPreviewsAsync();
            })));
        _settingsViewModel.DemoRequested += (_, on) => SetDemo(on);

        // The last saved schedule lets the widget show the countdown at once, even before the network is up.
        _appliedKey = CurrentScheduleKey();
        if (ScheduleCache.Load(_appliedKey) is { } cached)
        {
            _lastSchedule = cached;
            _scheduleKey = _appliedKey;
            _currentStatus = _evaluator.Evaluate(cached, ClockHelper.WholeSecond(DateTimeOffset.Now), TimeSpan.FromHours(1));
        }

        _tray.SetIconVisible(!_settingsService.Current.ShowTaskbarWidget);
        _tray.Initialize(_currentStatus);
        ApplyDisplayMode();
        await RefreshAsync();
        _timer.Start();
        ApplyUpdateSetting(checkNow: false);

        // Pin the icon next to the ^ arrow (once), instead of the hidden overflow list.
        if (!_settingsService.Current.ShowTaskbarWidget)
        {
            _ = TrayIconPromoter.PromoteOnceAsync();
        }

        _ = CheckForUpdatesAsync();
    }

    private void SaveWithoutRefresh(AppSettings settings)
    {
        _suppressSettingsRefresh = true;
        try
        {
            _settingsService.Save(settings);
        }
        catch (Exception ex)
        {
            Diag.Log("Settings: cannot save: " + ex.Message);
        }
        finally
        {
            _suppressSettingsRefresh = false;
        }
    }

    /// <summary>Shows either the draggable taskbar widget or the classic notification-area icon.</summary>
    private void ApplyDisplayMode()
    {
        var settings = _settingsService.Current;
        _tray.WidgetModeActive = settings.ShowTaskbarWidget;

        if (settings.ShowTaskbarWidget)
        {
            if (_widget is null)
            {
                _widget = new TaskbarWidgetWindow(settings.WidgetSizeDip, settings.WidgetWidthDip, settings.WidgetOffsetX, _currentStatus);
                _widget.Clicked += (_, _) => ShowSettings();
                _widget.ContextMenuRequested += (_, _) => _tray.ShowContextMenu();
                _widget.PlacementChanged += (_, placement) =>
                {
                    var current = _settingsService.Current;
                    current.WidgetOffsetX = placement.Offset;
                    current.WidgetWidthDip = placement.Width;
                    current.WidgetSizeDip = placement.Height;
                    SaveWithoutRefresh(current);
                };
                _widget.SetSelfClock(!_demoActive);
                _widget.Show();
            }

            _tray.SetIconVisible(false);
        }
        else
        {
            if (_widget is not null)
            {
                _widget.Shutdown();
                _widget = null;
            }


            _tray.SetIconVisible(true);
        }
    }

    /// <summary>Looping test mode: 8 h -> 0 in 5 s with colour change, then explosion + vibration.</summary>
    private void SetDemo(bool on)
    {
        if (on == _demoActive)
        {
            return;
        }

        _demoActive = on;
        _settingsViewModel?.SetDemoActive(on);
        _widget?.SetSelfClock(!on);
        _hasEvaluatedOnce = false;
        _suppressWarningToast = true;

        if (on)
        {
            _demoCycle = 0;
            _demoBlasted = false;
            _demoClock.Restart();
            // Once per rendered frame; a Send-priority timer here starved WPF rendering.
            CompositionTarget.Rendering += OnDemoFrame;
            DemoTick();
            return;
        }

        CompositionTarget.Rendering -= OnDemoFrame;
        _demoClock.Stop();
        _currentStatus = PowerStatusSnapshot.Empty("SvitloWidget");
        _ = RefreshAsync();
    }

    private void OnDemoFrame(object? sender, EventArgs e)
    {
        var time = ((RenderingEventArgs)e).RenderingTime;
        if (time == _demoFrame) return;
        _demoFrame = time;
        DemoTick();
    }

    private void DemoTick()
    {
        var t = _demoClock.Elapsed.TotalSeconds;
        var cycle = (int)(t / DemoCycle.CycleSeconds);
        if (cycle != _demoCycle)
        {
            _demoCycle = cycle;
            _demoBlasted = false;
        }

        var local = t - (cycle * DemoCycle.CycleSeconds);
        var (status, phase) = DemoCycle.At(local, DateTimeOffset.UnixEpoch.AddSeconds(cycle));

        if (phase == DemoPhase.Blast && !_demoBlasted)
        {
            _demoBlasted = true;
            _widget?.PlayBlast();
        }

        _currentStatus = status;
        _widget?.Update(status);

        // Tray icon / open windows do not need 60 fps.
        var nowMs = Environment.TickCount64;
        if (nowMs - _demoLastSlowUpdate >= 100)
        {
            _demoLastSlowUpdate = nowMs;
            _tray.Update(status);
            _settingsViewModel?.UpdateLiveStatus(status);
        }
    }

    private void InvalidateProviders()
    {
        _lvivProvider.InvalidateCache();
        foreach (var p in _regionProviders.Values) p.InvalidateCache();
    }

    private IPowerScheduleProvider GetProvider(AppSettings settings)
    {
        var region = OutageRegion.Find(settings.SourceId);
        if (region.Url is null) return _lvivProvider;

        if (!_regionProviders.TryGetValue(region.Id, out var provider))
        {
            provider = new RegionalJsonScheduleProvider(
                _httpClient, region,
                () => _settingsService.Current.LvivQueueGroup,
                () => TimeSpan.FromSeconds(Math.Clamp(_settingsService.Current.RefreshIntervalSeconds, 30, 3600)));
            _regionProviders.Clear(); // keep only the selected source in memory
            _regionProviders[region.Id] = provider;
        }

        return provider;
    }

    private void InvalidateSchedule()
    {
        _generation++;
        // Another source or queue makes the old schedule wrong; otherwise keep it until a new one arrives.
        if (_scheduleKey != CurrentScheduleKey())
        {
            _lastSchedule = null;
        }

        _fetchTask = null;
        InvalidateProviders();
    }

    private void ShowSettings()
    {
        if (_settingsViewModel is null)
        {
            return;
        }

        if (_settingsWindow is null)
        {
            // Created on demand and destroyed when hidden: a hidden WPF window keeps tens of MB resident.
            _settingsViewModel.LoadFromSettings();
            var window = new SettingsWindow(_settingsViewModel)
            {
                ShowInTaskbar = false
            };
            _settingsWindow = window;
            window.ExitRequested += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);
            window.IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is false && ReferenceEquals(_settingsWindow, window))
                {
                    _settingsWindow = null;
                    _settingsViewModel?.Flush();
                    Application.Current.Dispatcher.BeginInvoke(() =>
                    {
                        window.ForceClose();
                        MemoryTrimmer.RequestTrim();
                    });
                }
            };
        }

        _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Show();
        _settingsWindow.Activate();
        _ = _settingsViewModel.LoadPreviewsAsync();
    }

    /// <summary>Starts or stops the periodic update check according to the user's setting.</summary>
    private void ApplyUpdateSetting(bool checkNow)
    {
        if (_settingsService.Current.AutoUpdateEnabled)
        {
            if (!_updateTimer.IsEnabled)
            {
                _updateTimer.Start();
                if (checkNow)
                {
                    _ = CheckForUpdatesAsync();
                }
            }
        }
        else
        {
            _updateTimer.Stop();
        }
    }

    private async Task CheckForUpdatesAsync()
    {
        if (!_settingsService.Current.AutoUpdateEnabled)
        {
            return;
        }

        var currentVersion = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
        var updated = await _updateService.CheckAndApplyUpdateAsync(AppSettings.DefaultGitHubRepository, currentVersion);
        if (updated)
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task RefreshAsync()
    {
        // Re-arm the timer so the next tick lands just after the next whole second (no drift = no skipped seconds).
        var wall = DateTimeOffset.Now;
        _timer.Interval = ClockHelper.UntilNextSecond(wall);

        if (_demoActive)
        {
            return; // test mode owns the display
        }

        var settings = _settingsService.Current;
        var provider = GetProvider(settings);

        // Whole seconds only (early timer ticks count as the new second): the countdown decreases by exactly 1.
        var now = ClockHelper.WholeSecond(wall);

        // The (cached) provider call may take seconds on a network fetch; never let that freeze or reorder the clock.
        // Providers cache by the refresh interval themselves; polling them every second only allocates tasks.
        if (_fetchTask is null || (_fetchTask.IsCompleted && now >= _nextFetchCheck))
        {
            _nextFetchCheck = now.AddSeconds(_lastSchedule is null ? 3 : 10);
            _fetchTask = FetchAsync(provider, now, _generation, CurrentScheduleKey());
        }

        if (_fetchTask.IsCompleted)
        {
            await _fetchTask;
        }

        var nextStatus = _evaluator.Evaluate(_lastSchedule, now, TimeSpan.FromHours(1));

        var previous = _currentStatus;
        _currentStatus = nextStatus;

        // Time ran out and the schedule switches the power off: explosion + vibration around the widget.
        if (_hasEvaluatedOnce &&
            (previous.Kind is PowerStatusKind.PowerOnFar or PowerStatusKind.OutageApproaching or PowerStatusKind.OutageImminent) &&
            nextStatus.Kind == PowerStatusKind.PowerOff &&
            previous.TimeUntilNextChange is { } wasLeft && wasLeft <= TimeSpan.FromSeconds(5))
        {
            _widget?.PlayBlast();
        }

        _tray.Update(nextStatus);
        _widget?.Update(nextStatus);
        _settingsViewModel?.UpdateLiveStatus(nextStatus);

        CheckOtherPlaces(now, settings);

        if (_lastSchedule is null)
        {
            return; // still waiting for the first schedule: nothing to notify about yet
        }

        if (_hasEvaluatedOnce)
        {
            _notificationService.NotifyTransition(previous, nextStatus, settings);
        }
        else
        {
            _hasEvaluatedOnce = true;
            _suppressWarningToast = true;
        }

        CheckWarnings(nextStatus, settings);
    }

    private async Task FetchAsync(IPowerScheduleProvider provider, DateTimeOffset now, int generation, string key)
    {
        try
        {
            var schedule = await provider.GetScheduleAsync(now);
            if (generation != _generation)
            {
                return;
            }

            if (!ReferenceEquals(_lastSchedule, schedule))
            {
                ScheduleCache.Save(key, schedule);
            }

            var changed = _lastSchedule is { } old && _scheduleKey == key && !SameSchedule(old, schedule, now);
            _lastSchedule = schedule;
            _scheduleKey = key;

            var settings = _settingsService.Current;
            if (changed && settings.NotificationsEnabled && settings.NotifyOnScheduleChange)
            {
                _notificationService.ShowToast("Графік змінився", "Графік відключень оновлено. Перевірте новий час.");
            }
        }
        catch
        {
            // Keep the previous schedule.
        }
    }

    // Schedules of the places that are not selected, so each can warn with its own minutes.
    private readonly Dictionary<string, ScheduleSnapshot> _others = [];
    private readonly HashSet<(string, long, int)> _otherFired = [];
    private readonly Dictionary<string, DateTimeOffset> _othersDue = [];
    private Task _othersTask = Task.CompletedTask;

    private static string PlaceKey(ScheduleProfile p) => $"{p.SourceId}|{p.Group}|{p.Name}";

    private Task<ScheduleSnapshot> FetchPlaceAsync(ScheduleProfile p)
    {
        // Temporary provider: only the parsed schedule stays in memory.
        var region = OutageRegion.Find(p.SourceId);
        IPowerScheduleProvider provider = region.Url is null
            ? new LvivOblenergoScheduleProvider(_httpClient, () => p.Group, () => TimeSpan.Zero)
            : new RegionalJsonScheduleProvider(_httpClient, region, () => p.Group, () => TimeSpan.Zero);
        return provider.GetScheduleAsync(DateTimeOffset.Now);
    }

    private async Task FetchOthersAsync(List<ScheduleProfile> places)
    {
        foreach (var p in places)
        {
            var key = PlaceKey(p);
            try
            {
                var schedule = await FetchPlaceAsync(p);
                var settings = _settingsService.Current;
                if (_others.TryGetValue(key, out var old) && settings.NotificationsEnabled &&
                    (p.NotifyOnScheduleChange ?? settings.NotifyOnScheduleChange) && !SameSchedule(old, schedule, DateTimeOffset.Now))
                {
                    _notificationService.ShowToast($"{p.Name}: графік змінився", "Перевірте новий час відключень.");
                }

                _others[key] = schedule;
            }
            catch { /* keep the previous copy, retry later */ }
        }
    }

    private void CheckOtherPlaces(DateTimeOffset now, AppSettings settings)
    {
        if (!settings.NotificationsEnabled) return;
        var places = settings.Profiles.Where((_, i) => i != settings.ActiveProfile).ToList();
        if (_othersTask.IsCompleted)
        {
            // Each place is downloaded at its own interval.
            var due = places.Where(p => !_othersDue.TryGetValue(PlaceKey(p), out var at) || now >= at).ToList();
            foreach (var p in due)
                _othersDue[PlaceKey(p)] = now.AddSeconds(Math.Clamp(p.RefreshIntervalSeconds ?? settings.RefreshIntervalSeconds, 30, 3600));
            if (due.Count > 0) _othersTask = FetchOthersAsync(due);
        }

        if (!settings.NotifyOnApproaching) return;
        foreach (var p in places)
        {
            var key = PlaceKey(p);
            if (!_others.TryGetValue(key, out var schedule)) continue;
            // Already without power: the next slot is not news.
            if (schedule.Outages.Any(o => o.Contains(now))) continue;
            var next = schedule.Outages.Where(o => o.Start > now).OrderBy(o => o.Start).FirstOrDefault();
            if (next is null) continue;
            var left = next.Start - now;
            var crossed = (p.WarningMinutes ?? settings.WarningMinutes)
                .Where(m => left <= TimeSpan.FromMinutes(m) && _otherFired.Add((key, next.Start.UtcTicks, m)))
                .ToList();
            if (crossed.Count > 0)
            {
                _notificationService.ShowToast($"{p.Name}: скоро відключення",
                    $"Через {(int)Math.Ceiling(left.TotalMinutes)} хв, о {next.Start.LocalDateTime:HH:mm}.");
            }
        }
    }

    private string CurrentScheduleKey() =>
        $"{_settingsService.Current.SourceId}|{_settingsService.Current.LvivQueueGroup}";

    /// <summary>Compares only what is still ahead, so passed outages and midnight do not count as a change.</summary>
    private static bool SameSchedule(ScheduleSnapshot a, ScheduleSnapshot b, DateTimeOffset now)
    {
        IEnumerable<(DateTimeOffset, DateTimeOffset)> Ahead(ScheduleSnapshot s) => s.Outages
            .Where(o => o.End > now)
            .Select(o => (o.Start > now ? o.Start : now, o.End));

        return a.IsEmergencyActive == b.IsEmergencyActive && Ahead(a).SequenceEqual(Ahead(b));
    }

    /// <summary>Toast for each configured "N minutes before" warning, once per outage.</summary>
    private void CheckWarnings(PowerStatusSnapshot status, AppSettings settings)
    {
        var silent = _suppressWarningToast;
        _suppressWarningToast = false;

        if (status.Kind is not (PowerStatusKind.PowerOnFar or PowerStatusKind.OutageApproaching or PowerStatusKind.OutageImminent) ||
            status.TimeUntilNextChange is not { } left ||
            status.NextChangeAt is not { } at)
        {
            return;
        }

        if (at.UtcTicks != _warningsFor)
        {
            _warningsFor = at.UtcTicks;
            _firedWarnings.Clear();
        }

        var crossed = settings.WarningMinutes
            .Where(m => left <= TimeSpan.FromMinutes(m) && !_firedWarnings.Contains(m))
            .ToList();
        if (crossed.Count == 0)
        {
            return;
        }

        foreach (var m in crossed)
        {
            _firedWarnings.Add(m);
        }

        if (silent || !settings.NotificationsEnabled || !settings.NotifyOnApproaching)
        {
            return;
        }

        var minutes = Math.Max(1, (int)Math.Ceiling(left.TotalMinutes));
        _notificationService.ShowToast(settings.Profiles.Count > 1 && settings.ActiveProfile < settings.Profiles.Count
            ? $"{settings.Profiles[settings.ActiveProfile].Name}: скоро відключення" : "Скоро відключення світла", $"Через {minutes} хв. {status.StatusDetail}");
    }

    public void Dispose()
    {
        _settingsViewModel?.Flush();
        _timer.Stop();
        _updateTimer.Stop();
        CompositionTarget.Rendering -= OnDemoFrame;
        _widget?.Shutdown();
        _tray.Dispose();
        _settingsWindow?.ForceClose();
        _httpClient.Dispose();
    }
}
