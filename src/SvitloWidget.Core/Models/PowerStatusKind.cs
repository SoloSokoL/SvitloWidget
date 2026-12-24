namespace SvitloWidget.Core.Models;

/// <summary>
/// High-level power availability state displayed on the taskbar ring indicator.
/// </summary>
public enum PowerStatusKind
{
    /// <summary>No schedule data is available.</summary>
    NoData = 0,

    /// <summary>Power is on and the next outage is beyond the warning threshold (green).</summary>
    PowerOnFar = 1,

    /// <summary>Power is on, but an outage is approaching within the warning threshold (yellow).</summary>
    OutageApproaching = 2,

    /// <summary>Power is currently off according to schedule (red).</summary>
    PowerOff = 3,

    /// <summary>Emergency / unscheduled outage is active (distinct emergency status).</summary>
    EmergencyOutage = 4,

    /// <summary>Power is on, but the outage starts in under 10 minutes (red).</summary>
    OutageImminent = 5
}
