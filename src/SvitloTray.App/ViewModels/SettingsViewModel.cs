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

    private ScheduleProviderKind _providerKind;
    private string _lvivQueueGroup = "1.1";
    private int _refreshIntervalSeconds = 120;
    private MockScenario _mockScenario;
    private string _newWarningText = string.Empty;
    private bool _notificationsEnabled;
    private bool _startWithWindows;
    private bool _manualEmergencyActive;
    private string _manualScheduleText = string.Empty;

    private string _liveStatusTitle = "Оновлення...";
    private string _liveStatusDetail = string.Empty;
    private string _liveCountdown = "--:--";
    private Brush _liveStatusBrush = Brushes.Gray;

    public SettingsViewModel(
        ISettingsService settingsService,
        IStartupService startupService,
        PowerStatusSnapshot currentStatus)
    {
        _settingsService = settingsService;
        _startupService = startupService;

        ProviderOptions =
        [
            new(ScheduleProviderKind.LvivOblenergo, "Львівобленерго (poweron.loe.lviv.ua)"),
            new(ScheduleProviderKind.Mock, "Тестовий режим (фіктивні графіки)"),
            new(ScheduleProviderKind.Manual, "Ручний графік")
        ];

        GroupOptions = LvivOblenergoHtmlParser.SupportedGroups;

        ScenarioOptions =
        [
            new(MockScenario.PowerOnFar, "Світло є (відключення далеко)"),
            new(MockScenario.OutageApproaching, "Відключення наближається (15 хв)"),
            new(MockScenario.PowerOff, "Світла немає (за графіком)"),
            new(MockScenario.EmergencyOutage, "Аварійне відключення"),
            new(MockScenario.AcceleratedDemoCycle, "Демо-цикл (усі стани за 40 сек)")
        ];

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

    public IReadOnlyList<OptionItem<ScheduleProviderKind>> ProviderOptions { get; }
    public IReadOnlyList<string> GroupOptions { get; }
    public IReadOnlyList<OptionItem<MockScenario>> ScenarioOptions { get; }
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

    public ScheduleProviderKind ProviderKind
    {
        get => _providerKind;
        set
        {
            if (SetField(ref _providerKind, value))
            {
                OnPropertyChanged(nameof(IsLvivMode));
                OnPropertyChanged(nameof(IsMockMode));
                OnPropertyChanged(nameof(IsManualMode));
            }
        }
    }

    public bool IsLvivMode => ProviderKind == ScheduleProviderKind.LvivOblenergo;
    public bool IsMockMode => ProviderKind == ScheduleProviderKind.Mock;
    public bool IsManualMode => ProviderKind == ScheduleProviderKind.Manual;

    public string LvivQueueGroup
    {
        get => _lvivQueueGroup;
        set => SetField(ref _lvivQueueGroup, value);
    }

    public int RefreshIntervalSeconds
    {
        get => _refreshIntervalSeconds;
        set => SetField(ref _refreshIntervalSeconds, Math.Clamp(value, 30, 3600));
    }

    public MockScenario MockScenario
    {
        get => _mockScenario;
        set => SetField(ref _mockScenario, value);
    }

    public bool NotificationsEnabled
    {
        get => _notificationsEnabled;
        set => SetField(ref _notificationsEnabled, value);
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set => SetField(ref _startWithWindows, value);
    }

    public bool ManualEmergencyActive
    {
        get => _manualEmergencyActive;
        set => SetField(ref _manualEmergencyActive, value);
    }

    public string ManualScheduleText
    {
        get => _manualScheduleText;
        set => SetField(ref _manualScheduleText, value);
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
        ProviderKind = current.ProviderKind;
        LvivQueueGroup = current.LvivQueueGroup;
        RefreshIntervalSeconds = current.RefreshIntervalSeconds;
        MockScenario = current.MockScenario;
        Warnings.Clear();
        foreach (var m in current.WarningMinutes.OrderByDescending(m => m))
        {
            Warnings.Add(m);
        }

        NotificationsEnabled = current.NotificationsEnabled;
        StartWithWindows = _startupService.IsEnabled() || current.StartWithWindows;
        ManualEmergencyActive = current.ManualEmergencyActive;
        ManualScheduleText = string.Join(
            Environment.NewLine,
            current.ManualOutages.Select(o => $"{o.StartTime}-{o.EndTime}"));
    }

    public void UpdateLiveStatus(PowerStatusSnapshot status)
    {
        LiveStatusTitle = status.StatusTitle;
        LiveStatusDetail = status.StatusDetail ?? string.Empty;
        LiveCountdown = status.TimeUntilNextChange.HasValue
            ? TrayIconService.FormatCountdown(status.TimeUntilNextChange.Value)
            : "--:--";

        LiveStatusBrush = status.Kind switch
        {
            PowerStatusKind.PowerOnFar => new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E)),
            PowerStatusKind.OutageApproaching => new SolidColorBrush(Color.FromRgb(0xFA, 0xCC, 0x15)),
            PowerStatusKind.PowerOff => new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)),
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
        var updated = new AppSettings
        {
            ProviderKind = ProviderKind,
            LvivQueueGroup = string.IsNullOrWhiteSpace(LvivQueueGroup) ? "1.1" : LvivQueueGroup,
            RefreshIntervalSeconds = RefreshIntervalSeconds,
            MockScenario = MockScenario,
            WarningMinutes = Warnings.OrderByDescending(m => m).ToList(),
            NotificationsEnabled = NotificationsEnabled,
            NotifyOnApproaching = current.NotifyOnApproaching,
            NotifyOnOutageStart = current.NotifyOnOutageStart,
            NotifyOnPowerRestored = current.NotifyOnPowerRestored,
            NotifyOnEmergency = current.NotifyOnEmergency,
            StartWithWindows = StartWithWindows,
            ManualEmergencyActive = ManualEmergencyActive,
            ManualOutages = ParseManualOutages(ManualScheduleText),
            ShowTaskbarWidget = current.ShowTaskbarWidget,
            WidgetSizeDip = current.WidgetSizeDip,
            WidgetOffsetX = current.WidgetOffsetX
        };

        _startupService.SetEnabled(StartWithWindows);
        _settingsService.Save(updated);
        Saved?.Invoke(this, EventArgs.Empty);
    }

    private static List<ManualOutageEntry> ParseManualOutages(string raw)
    {
        var list = new List<ManualOutageEntry>();
        var lines = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
        {
            var parts = line.Split(['-', '–'], StringSplitOptions.TrimEntries);
            if (parts.Length == 2 &&
                TimeOnly.TryParse(parts[0], out var start) &&
                TimeOnly.TryParse(parts[1], out var end))
            {
                list.Add(new ManualOutageEntry
                {
                    StartTime = start.ToString("HH:mm"),
                    EndTime = end.ToString("HH:mm")
                });
            }
        }

        return list;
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
