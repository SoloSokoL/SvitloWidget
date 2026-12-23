using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;
using SvitloTray.App.Tray;
using SvitloTray.Core.Models;
using SvitloTray.Core.Providers;
using SvitloTray.Infrastructure.Settings;
using SvitloTray.Infrastructure.Startup;

namespace SvitloTray.App.ViewModels;

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _execute(parameter);
}

public sealed record OptionItem<T>(T Value, string Label);

public sealed class SettingsViewModel : INotifyPropertyChanged
{
    private readonly ISettingsService _settingsService;
    private readonly IStartupService _startupService;

    private string _lvivQueueGroup = "1.1";
    private int _refreshIntervalSeconds = 120;
    private string _newWarningText = string.Empty;
    private bool _notificationsEnabled;
    private bool _startWithWindows;
    private bool _autoUpdateEnabled = true;
    private bool _notifyOnScheduleChange = true;
    private bool _demoUnlocked;
    private bool _demoActive;
    private bool _suppressDemoEvent;

    private string _liveStatusTitle = "Оновлення...";
    private string _liveStatusDetail = string.Empty;
    private string _liveCountdown = "--:--";
    private double _liveCountdownSize = 24;
    private Brush _liveStatusBrush = Brushes.Gray;

    public SettingsViewModel(
        ISettingsService settingsService,
        IStartupService startupService,
        PowerStatusSnapshot currentStatus)
    {
        _settingsService = settingsService;
        _startupService = startupService;

        UpdateGroupOptions();

        SaveCommand = new RelayCommand(_ => Save());
        AddWarningCommand = new RelayCommand(_ => AddWarning());
        RemoveWarningCommand = new RelayCommand(p =>
        {
            if (p is int minutes)
            {
                Warnings.Remove(minutes);
            }
        });

        LoadFromSettings();
        UpdateLiveStatus(currentStatus);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? Saved;

    /// <summary>Raised when the user flips the (hidden) test-mode switch.</summary>
    public event EventHandler<bool>? DemoRequested;

    /// <summary>Becomes true after 5 quick clicks on the status panel; lives as long as the app runs.</summary>
    public bool DemoUnlocked
    {
        get => _demoUnlocked;
        private set => SetField(ref _demoUnlocked, value);
    }

    public bool DemoActive
    {
        get => _demoActive;
        set
        {
            if (SetField(ref _demoActive, value) && !_suppressDemoEvent)
            {
                DemoRequested?.Invoke(this, value);
            }
        }
    }

    public void UnlockDemo() => DemoUnlocked = true;

    public void SetDemoActive(bool active)
    {
        _suppressDemoEvent = true;
        try
        {
            DemoActive = active;
        }
        finally
        {
            _suppressDemoEvent = false;
        }
    }

    /// <summary>Queue names of the selected source (differs between operators).</summary>
    public ObservableCollection<string> GroupOptions { get; } = [];
    public IReadOnlyList<OutageRegion> SourceOptions { get; } = OutageRegion.All;

    public double LiveCountdownSize
    {
        get => _liveCountdownSize;
        private set => SetField(ref _liveCountdownSize, value);
    }

    private string _sourceId = OutageRegion.LvivOfficialId;
    private Dictionary<string, string> _queueBySource = [];
    public string SourceId
    {
        get => _sourceId;
        set
        {
            var previous = _sourceId;
            if (SetField(ref _sourceId, value))
            {
                _queueBySource[previous] = _lvivQueueGroup;
                if (_queueBySource.TryGetValue(value, out var saved))
                {
                    _lvivQueueGroup = saved;
                }

                UpdateGroupOptions();
            }
        }
    }

    private void UpdateGroupOptions()
    {
        var region = OutageRegion.Find(_sourceId);
        var keep = region.NormalizeGroup(_lvivQueueGroup);
        // Most operators share the same queues: leave the list alone so the ComboBox keeps its selection.
        if (!GroupOptions.SequenceEqual(region.Groups))
        {
            GroupOptions.Clear();
            foreach (var g in region.Groups)
            {
                GroupOptions.Add(g);
            }
        }

        // Clearing the list drops the ComboBox selection, and re-announcing the same value does not
        // bring it back. Announce an empty value first, so the real one is seen as a change.
        _lvivQueueGroup = string.Empty;
        OnPropertyChanged(nameof(LvivQueueGroup));
        _lvivQueueGroup = keep;
        OnPropertyChanged(nameof(LvivQueueGroup));
    }
    public ICommand SaveCommand { get; }
    public ICommand AddWarningCommand { get; }
    public ICommand RemoveWarningCommand { get; }

    /// <summary>Minutes-before-outage warnings, largest first.</summary>
    public ObservableCollection<int> Warnings { get; } = [];

    public string NewWarningText
    {
        get => _newWarningText;
        set => SetField(ref _newWarningText, value);
    }

    public string LvivQueueGroup
    {
        get => _lvivQueueGroup;
        set
        {
            // ComboBox pushes null while its items are being replaced: ignore it.
            if (!string.IsNullOrWhiteSpace(value))
            {
                SetField(ref _lvivQueueGroup, OutageRegion.Find(_sourceId).NormalizeGroup(value));
            }
        }
    }

    public int RefreshIntervalSeconds
    {
        get => _refreshIntervalSeconds;
        set => SetField(ref _refreshIntervalSeconds, Math.Clamp(value, 30, 3600));
    }

    public bool NotificationsEnabled
    {
        get => _notificationsEnabled;
        set => SetField(ref _notificationsEnabled, value);
    }

    public bool NotifyOnScheduleChange
    {
        get => _notifyOnScheduleChange;
        set => SetField(ref _notifyOnScheduleChange, value);
    }

    public bool AutoUpdateEnabled
    {
        get => _autoUpdateEnabled;
        set => SetField(ref _autoUpdateEnabled, value);
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set => SetField(ref _startWithWindows, value);
    }

    public string LiveStatusTitle
    {
        get => _liveStatusTitle;
        private set => SetField(ref _liveStatusTitle, value);
    }

    public string LiveStatusDetail
    {
        get => _liveStatusDetail;
        private set => SetField(ref _liveStatusDetail, value);
    }

    public string LiveCountdown
    {
        get => _liveCountdown;
        private set => SetField(ref _liveCountdown, value);
    }

    public Brush LiveStatusBrush
    {
        get => _liveStatusBrush;
        private set => SetField(ref _liveStatusBrush, value);
    }

    public void LoadFromSettings()
    {
        var current = _settingsService.Current;
        SourceId = OutageRegion.Find(current.SourceId).Id;
        LvivQueueGroup = current.LvivQueueGroup;
        _queueBySource = new(current.QueueBySource ?? []);
        RefreshIntervalSeconds = current.RefreshIntervalSeconds;
        Warnings.Clear();
        foreach (var m in current.WarningMinutes.OrderByDescending(m => m))
        {
            Warnings.Add(m);
        }

        NotificationsEnabled = current.NotificationsEnabled;
        AutoUpdateEnabled = current.AutoUpdateEnabled;
        NotifyOnScheduleChange = current.NotifyOnScheduleChange;
        StartWithWindows = _startupService.IsEnabled() || current.StartWithWindows;
    }

    public void UpdateLiveStatus(PowerStatusSnapshot status)
    {
        LiveStatusTitle = status.StatusTitle;
        LiveStatusDetail = status.StatusDetail ?? string.Empty;
        LiveCountdown = status.TimeUntilNextChange.HasValue
            ? TrayIconService.FormatCountdown(status.TimeUntilNextChange.Value)
            : TrayIconService.NoTimerText(status);
        LiveCountdownSize = status.TimeUntilNextChange.HasValue ? 24 : 14;

        LiveStatusBrush = status.Kind switch
        {
            PowerStatusKind.PowerOnFar => new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E)),
            PowerStatusKind.OutageApproaching => new SolidColorBrush(Color.FromRgb(0xFA, 0xCC, 0x15)),
            PowerStatusKind.PowerOff or PowerStatusKind.OutageImminent => new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)),
            PowerStatusKind.EmergencyOutage => new SolidColorBrush(Color.FromRgb(0xF9, 0x73, 0x16)),
            _ => new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF))
        };
    }

    private void AddWarning()
    {
        if (!int.TryParse(NewWarningText.Trim(), out var minutes) || minutes is < 1 or > 720)
        {
            return;
        }

        if (!Warnings.Contains(minutes))
        {
            var index = 0;
            while (index < Warnings.Count && Warnings[index] > minutes)
            {
                index++;
            }

            Warnings.Insert(index, minutes);
        }

        NewWarningText = string.Empty;
    }

    private void Save()
    {
        var current = _settingsService.Current;
        _queueBySource[SourceId] = LvivQueueGroup;
        var updated = new AppSettings
        {
            ProviderKind = ScheduleProviderKind.LvivOblenergo,
            SourceId = SourceId,
            LvivQueueGroup = OutageRegion.Find(SourceId).NormalizeGroup(LvivQueueGroup),
            QueueBySource = new(_queueBySource),
            RefreshIntervalSeconds = RefreshIntervalSeconds,
            MockScenario = current.MockScenario,
            WarningMinutes = Warnings.OrderByDescending(m => m).ToList(),
            NotificationsEnabled = NotificationsEnabled,
            NotifyOnApproaching = current.NotifyOnApproaching,
            NotifyOnOutageStart = current.NotifyOnOutageStart,
            NotifyOnPowerRestored = current.NotifyOnPowerRestored,
            NotifyOnEmergency = current.NotifyOnEmergency,
            NotifyOnScheduleChange = NotifyOnScheduleChange,
            StartWithWindows = StartWithWindows,
            AutoUpdateEnabled = AutoUpdateEnabled,
            ManualEmergencyActive = current.ManualEmergencyActive,
            ManualOutages = current.ManualOutages,
            ShowTaskbarWidget = current.ShowTaskbarWidget,
            WidgetSizeDip = current.WidgetSizeDip,
            WidgetWidthDip = current.WidgetWidthDip,
            WidgetOffsetX = current.WidgetOffsetX
        };

        _startupService.SetEnabled(StartWithWindows);
        _settingsService.Save(updated);
        Saved?.Invoke(this, EventArgs.Empty);
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
