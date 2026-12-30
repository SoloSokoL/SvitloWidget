namespace SvitloWidget.Core.Models;

/// <summary>
/// Predefined scenarios for the built-in test/mock schedule provider.
/// </summary>
public enum MockScenario
{
    /// <summary>Power is on, next outage is ~2.5 hours away (green).</summary>
    PowerOnFar = 0,

    /// <summary>Power is on, outage starts in 15 minutes (yellow).</summary>
    OutageApproaching = 1,

    /// <summary>Power is currently off for ~1.5 hours (red).</summary>
    PowerOff = 2,

    /// <summary>Emergency outage is active.</summary>
    EmergencyOutage = 3,

    /// <summary>Accelerated cycle that rotates through all states every ~40 seconds.</summary>
    AcceleratedDemoCycle = 4
}

/// <summary>
/// Identifies the active schedule data source.
/// </summary>
public enum ScheduleProviderKind
{
    Mock = 0,
    Manual = 1,
    LvivOblenergo = 2
}

/// <summary>
/// Persisted user settings for SvitloWidget.
/// </summary>
public sealed class AppSettings
{
    public ScheduleProviderKind ProviderKind { get; set; } = ScheduleProviderKind.LvivOblenergo;

    /// <summary>Selected data source, see <see cref="OutageRegion"/>.</summary>
    public string SourceId { get; set; } = OutageRegion.LvivOfficialId;

    public string LvivQueueGroup { get; set; } = "1.1";

    /// <summary>Last queue chosen for each source, so switching regions does not lose it.</summary>
    public Dictionary<string, string> QueueBySource { get; set; } = [];

    public List<ScheduleProfile> Profiles { get; set; } = [];
    public int ActiveProfile { get; set; }

    public int RefreshIntervalSeconds { get; set; } = 120;

    public MockScenario MockScenario { get; set; } = MockScenario.PowerOnFar;

    /// <summary>
    /// Minutes before an outage at which a Windows notification is shown (any number of entries).
    /// Colours are fixed: yellow below 1 hour, red below 10 minutes.
    /// </summary>
    public List<int> WarningMinutes { get; set; } = [60, 30, 10, 5];

    public bool NotificationsEnabled { get; set; } = true;
    public bool NotifyOnApproaching { get; set; } = true;
    public bool NotifyOnOutageStart { get; set; } = true;
    public bool NotifyOnPowerRestored { get; set; } = true;
    public bool NotifyOnEmergency { get; set; } = true;
    public bool NotifyOnScheduleChange { get; set; } = true;

    public bool StartWithWindows { get; set; } = false;

    /// <summary>Checks GitHub Releases periodically and installs updates silently. On by default.</summary>
    public bool AutoUpdateEnabled { get; set; } = true;

    /// <summary>GitHub repository used for automatic updates (fixed, not user-configurable).</summary>
    public const string DefaultGitHubRepository = "SoloSokoL/SvitloWidget";

    /// <summary>
    /// User-defined outages for <see cref="ScheduleProviderKind.Manual"/>.
    /// </summary>
    public List<ManualOutageEntry> ManualOutages { get; set; } = [];

    public bool ManualEmergencyActive { get; set; } = false;

    /// <summary>
    /// true: draw the ring as a draggable widget directly on the taskbar; false: classic notification-area icon.
    /// </summary>
    public bool ShowTaskbarWidget { get; set; } = true;

    /// <summary>Widget height in device-independent pixels .</summary>
    public double WidgetSizeDip { get; set; } = 28;

    /// <summary>Widget width (DIP) set by the user. null = about 2.1x the height.</summary>
    public double? WidgetWidthDip { get; set; }

    /// <summary>Widget left offset from the taskbar's left edge (DIP). null = next to the notification area.</summary>
    public double? WidgetOffsetX { get; set; }
}

/// <summary>
/// Daily recurring outage window in local HH:mm format for manual schedules.
/// </summary>
public sealed class ManualOutageEntry
{
    public string StartTime { get; set; } = "14:00";
    public string EndTime { get; set; } = "18:00";
}

public sealed class ScheduleProfile
{
    public string Name { get; set; } = "Дім";
    public string Icon { get; set; } = "\uE80F"; // Segoe Fluent/MDL2 glyph
    public string SourceId { get; set; } = OutageRegion.LvivOfficialId;
    public string Group { get; set; } = "1.1";
    public List<int>? WarningMinutes { get; set; }
    public int? RefreshIntervalSeconds { get; set; }
    public bool? NotifyOnScheduleChange { get; set; }
}
