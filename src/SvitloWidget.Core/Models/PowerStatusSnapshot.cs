namespace SvitloWidget.Core.Models;

/// <summary>
/// Evaluated power status used to render the tray ring, tooltip, and notifications.
/// </summary>
public sealed record PowerStatusSnapshot(
    PowerStatusKind Kind,
    double RingProgress,
    TimeSpan? TimeUntilNextChange,
    DateTimeOffset? NextChangeAt,
    OutageSlot? ActiveOutage,
    OutageSlot? NextOutage,
    string SourceName,
    string StatusTitle,
    string? StatusDetail)
{
    public static PowerStatusSnapshot Empty(string sourceName) => new(
        Kind: PowerStatusKind.NoData,
        RingProgress: 0.0,
        TimeUntilNextChange: null,
        NextChangeAt: null,
        ActiveOutage: null,
        NextOutage: null,
        SourceName: sourceName,
        StatusTitle: "Немає даних про графік",
        StatusDetail: null);
}
