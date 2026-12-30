using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SvitloWidget.App.Tray;
using SvitloWidget.App.Views;
using SvitloWidget.Core.Models;
using SvitloWidget.Core.Providers;
using SvitloWidget.Infrastructure.Settings;
using SvitloWidget.Infrastructure.Startup;

namespace SvitloWidget.App.ViewModels;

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
    private bool _loading;
    // Only for the slider: dragging it would otherwise write the file dozens of times.
    private readonly DispatcherTimer _saveDelay = new() { Interval = TimeSpan.FromMilliseconds(400) };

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

        _saveDelay.Tick += (_, _) => Save();
        Warnings.CollectionChanged += (_, _) => AutoSave();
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
                AutoSave();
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
    public ObservableCollection<ProfileItem> Profiles { get; } = [];
    public IReadOnlyList<ProfileItem> Rows => SelectedProfile is { } p ? [p] : [];
    public Func<ScheduleProfile, Task<ScheduleSnapshot>>? Preview { get; set; }
    private ProfileItem? _selected;
    public ProfileItem? SelectedProfile
    {
        get => _selected;
        set
        {
            if (value is not null) Flush(); // a pending slider change belongs to the previous place
            if (value is null || !SetField(ref _selected, value) || _loading) return;
            _loading = true;
            SourceId = value.Model.SourceId;
            LvivQueueGroup = value.Model.Group;
            ShowWarnings(value.Model.WarningMinutes ?? [.. Warnings]);
            RefreshIntervalSeconds = value.Model.RefreshIntervalSeconds ?? RefreshIntervalSeconds;
            NotifyOnScheduleChange = value.Model.NotifyOnScheduleChange ?? NotifyOnScheduleChange;
            _loading = false;
            Save();
        }
    }
    public ICommand AddProfileCommand => new RelayCommand(_ =>
    {
        var number = 1;
        while (Profiles.Any(p => p.Name == $"Графік {number}")) number++;
        var item = new ProfileItem(new() { Name = $"Графік {number}", SourceId = SourceId, Group = LvivQueueGroup, WarningMinutes = [.. Warnings], RefreshIntervalSeconds = RefreshIntervalSeconds, NotifyOnScheduleChange = NotifyOnScheduleChange }, AutoSave);
        Profiles.Add(item);
        SelectedProfile = item;
        Save();
        _ = LoadPreviewsAsync();
    }, _ => Profiles.Count < 5);
    public ICommand RemoveProfileCommand => new RelayCommand(p =>
    {
        if (p is not ProfileItem item || Profiles.Count < 2) return;
        var wasSelected = item == SelectedProfile;
        Profiles.Remove(item);
        if (wasSelected) SelectedProfile = Profiles[0];
        else Save();
    });

    public async Task LoadPreviewsAsync()
    {
        foreach (var item in Profiles.ToList())
        {
            try { if (Preview is not null) item.Show(await Preview(item.Model)); }
            catch { item.Fail(); }
            OnPropertyChanged(nameof(Rows));
        }
    }

    private void ShowWarnings(IEnumerable<int> minutes)
    {
        var list = minutes.OrderByDescending(m => m).ToList();
        Warnings.Clear();
        foreach (var m in list) Warnings.Add(m);
    }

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
                if (SetField(ref _lvivQueueGroup, OutageRegion.Find(_sourceId).NormalizeGroup(value)))
                {
                    AutoSave();
                }
            }
        }
    }

    public int RefreshIntervalSeconds
    {
        get => _refreshIntervalSeconds;
        set
        {
            if (SetField(ref _refreshIntervalSeconds, Math.Clamp(value, 30, 3600)) && !_loading)
            {
                _saveDelay.Stop();
                _saveDelay.Start();
            }
        }
    }

    public bool NotificationsEnabled
    {
        get => _notificationsEnabled;
        set
        {
            if (SetField(ref _notificationsEnabled, value))
            {
                AutoSave();
            }
        }
    }

    public bool NotifyOnScheduleChange
    {
        get => _notifyOnScheduleChange;
        set
        {
            if (SetField(ref _notifyOnScheduleChange, value))
            {
                AutoSave();
            }
        }
    }

    public bool AutoUpdateEnabled
    {
        get => _autoUpdateEnabled;
        set
        {
            if (SetField(ref _autoUpdateEnabled, value))
            {
                AutoSave();
            }
        }
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            if (SetField(ref _startWithWindows, value))
            {
                AutoSave();
            }
        }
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
        _loading = true;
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
        Profiles.Clear();
        var saved = current.Profiles is { Count: > 0 } ? current.Profiles
            : [new ScheduleProfile { SourceId = SourceId, Group = LvivQueueGroup }];
        foreach (var p in saved.Take(5)) Profiles.Add(new ProfileItem(p, AutoSave));
        _selected = Profiles[Math.Clamp(current.ActiveProfile, 0, Profiles.Count - 1)];
        OnPropertyChanged(nameof(SelectedProfile));
        ShowWarnings(_selected.Model.WarningMinutes ?? current.WarningMinutes);
        NotifyOnScheduleChange = _selected.Model.NotifyOnScheduleChange ?? current.NotifyOnScheduleChange;
        RefreshIntervalSeconds = _selected.Model.RefreshIntervalSeconds ?? current.RefreshIntervalSeconds;
        StartWithWindows = _startupService.IsEnabled() || current.StartWithWindows;
        _loading = false;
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
            PowerStatusKind.PowerOnFar => Frozen(0x22, 0xC5, 0x5E),
            PowerStatusKind.OutageApproaching => Frozen(0xFA, 0xCC, 0x15),
            PowerStatusKind.PowerOff or PowerStatusKind.OutageImminent => Frozen(0xEF, 0x44, 0x44),
            PowerStatusKind.EmergencyOutage => Frozen(0xF9, 0x73, 0x16),
            _ => Frozen(0x9C, 0xA3, 0xAF)
        };
    }

    private static readonly Dictionary<Color, Brush> BrushCache = [];

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var color = Color.FromRgb(r, g, b);
        if (!BrushCache.TryGetValue(color, out var brush))
        {
            brush = new SolidColorBrush(color);
            brush.Freeze();
            BrushCache[color] = brush;
        }

        return brush;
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

    private void AutoSave()
    {
        if (!_loading)
        {
            Save();
        }
    }

    /// <summary>Writes a change that is still waiting for the slider delay.</summary>
    public void Flush()
    {
        if (_saveDelay.IsEnabled)
        {
            Save();
        }
    }

    private void Save()
    {
        _saveDelay.Stop();
        OnPropertyChanged(nameof(Rows));
        var current = _settingsService.Current;
        _queueBySource[SourceId] = LvivQueueGroup;
        var changed = false;
        if (SelectedProfile is { } sel)
        {
            changed = sel.Model.SourceId != SourceId || sel.Model.Group != LvivQueueGroup;
            sel.Model.SourceId = SourceId;
            sel.Model.Group = LvivQueueGroup;
            sel.Model.WarningMinutes = [.. Warnings];
            sel.Model.RefreshIntervalSeconds = RefreshIntervalSeconds;
            sel.Model.NotifyOnScheduleChange = NotifyOnScheduleChange;
        }
        var updated = new AppSettings
        {
            Profiles = Profiles.Select(p => p.Model).ToList(),
            ActiveProfile = Math.Max(0, Profiles.IndexOf(SelectedProfile!)),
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

        try
        {
            if (StartWithWindows != _startupService.IsEnabled())
            {
                _startupService.SetEnabled(StartWithWindows);
            }

            _settingsService.Save(updated);
            if (changed) _ = LoadPreviewsAsync();
        }
        catch (Exception ex)
        {
            Diag.Log("Settings: cannot save: " + ex.Message);
        }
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
