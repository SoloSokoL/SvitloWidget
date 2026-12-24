using Xunit;
using SvitloWidget.Core.Models;
using SvitloWidget.Core.Services;

namespace SvitloWidget.Core.Tests;

public sealed class DemoCycleTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Cycle_starts_at_eight_hours_and_is_green()
    {
        var (status, phase) = DemoCycle.At(0, Start);
        Assert.Equal(DemoPhase.Countdown, phase);
        Assert.Equal(PowerStatusKind.PowerOnFar, status.Kind);
        Assert.Equal(TimeSpan.FromHours(8), status.TimeUntilNextChange);
    }

    [Fact]
    public void Countdown_never_increases_and_reaches_zero()
    {
        var previous = TimeSpan.MaxValue;
        for (var t = 0.0; t < DemoCycle.CountdownSeconds; t += 0.016)
        {
            var left = DemoCycle.At(t, Start).Status.TimeUntilNextChange!.Value;
            Assert.True(left <= previous);
            previous = left;
        }

        Assert.True(previous < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Passes_through_amber_and_red_before_the_blast()
    {
        var kinds = new HashSet<PowerStatusKind>();
        for (var t = 0.0; t < DemoCycle.CountdownSeconds; t += 0.016)
        {
            kinds.Add(DemoCycle.At(t, Start).Status.Kind);
        }

        Assert.Contains(PowerStatusKind.OutageApproaching, kinds);
        Assert.Contains(PowerStatusKind.OutageImminent, kinds);
    }

    [Fact]
    public void Blast_phase_follows_the_countdown_and_shows_zero()
    {
        var (status, phase) = DemoCycle.At(DemoCycle.CountdownSeconds + 0.1, Start);
        Assert.Equal(DemoPhase.Blast, phase);
        Assert.Equal(PowerStatusKind.PowerOff, status.Kind);
        Assert.Equal(TimeSpan.Zero, status.TimeUntilNextChange);

        var (_, hold) = DemoCycle.At(DemoCycle.CountdownSeconds + DemoCycle.BlastSeconds + 0.1, Start);
        Assert.Equal(DemoPhase.Hold, hold);
    }
}
