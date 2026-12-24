using SvitloWidget.Core.Models;
using SvitloWidget.Core.Providers;
using SvitloWidget.Core.Services;
using Xunit;

namespace SvitloWidget.Core.Tests;

public sealed class MockScheduleProviderTests
{
    [Theory]
    [InlineData(MockScenario.PowerOnFar, PowerStatusKind.PowerOnFar)]
    [InlineData(MockScenario.OutageApproaching, PowerStatusKind.OutageApproaching)]
    [InlineData(MockScenario.PowerOff, PowerStatusKind.PowerOff)]
    [InlineData(MockScenario.EmergencyOutage, PowerStatusKind.EmergencyOutage)]
    public async Task MockScenario_EvaluatesToExpectedStatus(MockScenario scenario, PowerStatusKind expectedKind)
    {
        var now = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.FromHours(2));
        var provider = new MockScheduleProvider(() => scenario, now);
        var evaluator = new PowerStateEvaluator();

        var schedule = await provider.GetScheduleAsync(now);
        var status = evaluator.Evaluate(schedule, now, TimeSpan.FromMinutes(30));

        Assert.Equal(expectedKind, status.Kind);
    }
}
