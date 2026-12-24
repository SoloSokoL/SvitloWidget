using SvitloWidget.Core.Models;
using SvitloWidget.Core.Services;
using Xunit;

namespace SvitloWidget.Core.Tests;

public sealed class PowerStateEvaluatorTests
{
    private readonly PowerStateEvaluator _evaluator = new();
    private readonly DateTimeOffset _now = new(2026, 12, 11, 12, 0, 0, TimeSpan.FromHours(2));

    [Fact]
    public void Evaluate_NullSchedule_ReturnsNoData()
    {
        var result = _evaluator.Evaluate(null, _now, TimeSpan.FromMinutes(30));

        Assert.Equal(PowerStatusKind.NoData, result.Kind);
        Assert.Equal(0.0, result.RingProgress);
        Assert.Null(result.TimeUntilNextChange);
    }

    [Fact]
    public void Evaluate_PowerOnFar_ReturnsGreenWithCountdownAndProgress()
    {
        var schedule = new ScheduleSnapshot(
            "Test",
            _now,
            [
                new OutageSlot(_now.AddHours(-2), _now.AddHours(-1)),
                new OutageSlot(_now.AddHours(3), _now.AddHours(6))
            ]);

        var result = _evaluator.Evaluate(schedule, _now, TimeSpan.FromMinutes(30));

        Assert.Equal(PowerStatusKind.PowerOnFar, result.Kind);
        Assert.Equal(TimeSpan.FromHours(3), result.TimeUntilNextChange);
        Assert.InRange(result.RingProgress, 0.74, 0.76); // 3h remaining out of 4h window
    }

    [Fact]
    public void Evaluate_OutageWithinThreshold_ReturnsYellowApproaching()
    {
        var schedule = new ScheduleSnapshot(
            "Test",
            _now,
            [
                new OutageSlot(_now.AddMinutes(15), _now.AddHours(2))
            ]);

        var result = _evaluator.Evaluate(schedule, _now, TimeSpan.FromMinutes(30));

        Assert.Equal(PowerStatusKind.OutageApproaching, result.Kind);
        Assert.Equal(TimeSpan.FromMinutes(15), result.TimeUntilNextChange);
    }

    [Fact]
    public void Evaluate_OutageWithinTenMinutes_ReturnsRedImminent()
    {
        var schedule = new ScheduleSnapshot(
            "Test",
            _now,
            [
                new OutageSlot(_now.AddMinutes(9), _now.AddHours(2))
            ]);

        var result = _evaluator.Evaluate(schedule, _now, TimeSpan.FromHours(1));

        Assert.Equal(PowerStatusKind.OutageImminent, result.Kind);
    }

    [Fact]
    public void Evaluate_OutageWithinOneHour_ReturnsYellowApproaching()
    {
        var schedule = new ScheduleSnapshot(
            "Test",
            _now,
            [
                new OutageSlot(_now.AddMinutes(45), _now.AddHours(3))
            ]);

        var result = _evaluator.Evaluate(schedule, _now, TimeSpan.FromHours(1));

        Assert.Equal(PowerStatusKind.OutageApproaching, result.Kind);
    }

    [Fact]
    public void Evaluate_InsideScheduledOutage_ReturnsRedPowerOff()
    {
        var schedule = new ScheduleSnapshot(
            "Test",
            _now,
            [
                new OutageSlot(_now.AddMinutes(-30), _now.AddMinutes(90))
            ]);

        var result = _evaluator.Evaluate(schedule, _now, TimeSpan.FromMinutes(30));

        Assert.Equal(PowerStatusKind.PowerOff, result.Kind);
        Assert.Equal(TimeSpan.FromMinutes(90), result.TimeUntilNextChange);
        Assert.InRange(result.RingProgress, 0.74, 0.76); // 90m remaining out of 120m outage
    }

    [Fact]
    public void Evaluate_EmergencyActive_OverridesNormalStatus()
    {
        var schedule = new ScheduleSnapshot(
            "Test",
            _now,
            [
                new OutageSlot(_now.AddHours(2), _now.AddHours(4))
            ],
            IsEmergencyActive: true,
            EmergencyMessage: "Аварія на підстанції");

        var result = _evaluator.Evaluate(schedule, _now, TimeSpan.FromMinutes(30));

        Assert.Equal(PowerStatusKind.EmergencyOutage, result.Kind);
        Assert.Equal("Аварійне відключення", result.StatusTitle);
        Assert.Equal("Аварія на підстанції", result.StatusDetail);
    }
}
