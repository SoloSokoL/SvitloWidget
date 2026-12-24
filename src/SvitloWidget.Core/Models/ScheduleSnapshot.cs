namespace SvitloWidget.Core.Models;

/// <summary>
/// Schedule snapshot returned by a data provider.
/// </summary>
public sealed record ScheduleSnapshot(
    string SourceName,
    DateTimeOffset RetrievedAt,
    IReadOnlyList<OutageSlot> Outages,
    bool IsEmergencyActive = false,
    string? EmergencyMessage = null);
