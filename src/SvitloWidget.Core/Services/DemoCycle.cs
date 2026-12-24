using SvitloWidget.Core.Models;

namespace SvitloWidget.Core.Services;

public enum DemoPhase
{
    /// <summary>Fast countdown from 8 hours to 0.</summary>
    Countdown = 0,

    /// <summary>Time is up: the "outage" moment (explosion + vibration).</summary>
    Blast = 1,

    /// <summary>Short pause in the "power is off" state before the loop restarts.</summary>
    Hold = 2
}

/// <summary>
/// Test/demo mode: a looping animation that flies from 8 hours down to 0 in 5 seconds,
/// passing green -> amber -> red, then "switches the power off".
/// </summary>
public static class DemoCycle
{
    public static readonly TimeSpan StartFrom = TimeSpan.FromHours(8);
    public const double CountdownSeconds = 5.0;
    public const double BlastSeconds = 1.3;
    public const double HoldSeconds = 1.2;
    public const double CycleSeconds = CountdownSeconds + BlastSeconds + HoldSeconds;

    private const string Source = "Тестовий режим";

    /// <summary>Cubic ease-in-out: slow start, fast middle, slow finish (the last seconds are readable).</summary>
    public static double Ease(double p)
    {
        p = Math.Clamp(p, 0.0, 1.0);
        return p < 0.5 ? 4 * p * p * p : 1 - (Math.Pow((-2 * p) + 2, 3) / 2);
    }

    /// <param name="secondsInCycle">0 .. <see cref="CycleSeconds"/>.</param>
    /// <param name="cycleStart">Constant for the whole cycle (keeps tooltip keys stable).</param>
    public static (PowerStatusSnapshot Status, DemoPhase Phase) At(double secondsInCycle, DateTimeOffset cycleStart)
    {
        var anchor = cycleStart + StartFrom;
        var detail = "Демонстрація: 8 → 0 годин";

        if (secondsInCycle < CountdownSeconds)
        {
            var e = Ease(secondsInCycle / CountdownSeconds);
            var left = TimeSpan.FromSeconds(Math.Floor(StartFrom.TotalSeconds * (1 - e)));
            var imminent = left <= PowerStateEvaluator.ImminentThreshold;
            var approaching = left <= TimeSpan.FromHours(1);

            return (new PowerStatusSnapshot(
                Kind: imminent ? PowerStatusKind.OutageImminent
                    : approaching ? PowerStatusKind.OutageApproaching : PowerStatusKind.PowerOnFar,
                RingProgress: left.TotalSeconds / StartFrom.TotalSeconds,
                TimeUntilNextChange: left,
                NextChangeAt: anchor,
                ActiveOutage: null,
                NextOutage: null,
                SourceName: Source,
                StatusTitle: approaching ? "Відключення наближається" : "Світло є",
                StatusDetail: detail), DemoPhase.Countdown);
        }

        var phase = secondsInCycle < CountdownSeconds + BlastSeconds ? DemoPhase.Blast : DemoPhase.Hold;
        var off = phase == DemoPhase.Blast ? TimeSpan.Zero : TimeSpan.FromHours(2);

        return (new PowerStatusSnapshot(
            Kind: PowerStatusKind.PowerOff,
            RingProgress: 1.0,
            TimeUntilNextChange: off,
            NextChangeAt: anchor.AddHours(2),
            ActiveOutage: null,
            NextOutage: null,
            SourceName: Source,
            StatusTitle: "Світла немає",
            StatusDetail: detail), phase);
    }
}
