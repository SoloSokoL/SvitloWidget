namespace SvitloWidget.App.Tray;

/// <summary>
/// One place that decides "which whole second is it" and "when to wake up next".
/// DispatcherTimer can fire a few ms early or late; the bias makes an early tick still count as the new second,
/// so the countdown neither repeats nor skips a value because of timer jitter.
/// </summary>
internal static class ClockHelper
{
    private static readonly long BiasTicks = TimeSpan.FromMilliseconds(40).Ticks;

    public static DateTimeOffset WholeSecond(DateTimeOffset wall)
    {
        var ticks = wall.Ticks + BiasTicks;
        return new DateTimeOffset(ticks - (ticks % TimeSpan.TicksPerSecond), wall.Offset);
    }

    /// <summary>Interval that lands about 20 ms after the next second boundary.</summary>
    public static TimeSpan UntilNextSecond(DateTimeOffset wall) =>
        TimeSpan.FromMilliseconds(Math.Clamp(1000 - wall.Millisecond + 20, 20, 1020));
}
