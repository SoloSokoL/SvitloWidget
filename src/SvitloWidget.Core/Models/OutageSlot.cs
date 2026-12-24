namespace SvitloWidget.Core.Models;

/// <summary>
/// Category of an outage slot in a schedule.
/// </summary>
public enum OutageSlotKind
{
    Scheduled = 0,
    Emergency = 1
}

/// <summary>
/// Represents a single power outage interval in local time.
/// </summary>
public sealed record OutageSlot(
    DateTimeOffset Start,
    DateTimeOffset End,
    OutageSlotKind Kind = OutageSlotKind.Scheduled)
{
    public TimeSpan Duration => End > Start ? End - Start : TimeSpan.Zero;

    public bool Contains(DateTimeOffset timestamp) => timestamp >= Start && timestamp < End;
}
