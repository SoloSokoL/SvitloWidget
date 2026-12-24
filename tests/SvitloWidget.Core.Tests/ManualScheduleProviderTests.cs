using SvitloWidget.Core.Models;
using SvitloWidget.Core.Providers;
using Xunit;

namespace SvitloWidget.Core.Tests;

public sealed class ManualScheduleProviderTests
{
    [Fact]
    public async Task GetScheduleAsync_CrossMidnightWindow_EvaluatesCorrectly()
    {
        var entries = new List<ManualOutageEntry>
        {
            new() { StartTime = "22:00", EndTime = "02:00" }
        };
        var provider = new ManualScheduleProvider(() => entries, () => false);
        var now = new DateTimeOffset(2026, 12, 11, 23, 0, 0, TimeSpan.FromHours(2));

        var snapshot = await provider.GetScheduleAsync(now);

        Assert.Contains(snapshot.Outages, slot => slot.Contains(now));
    }

    [Fact]
    public async Task GetScheduleAsync_EmergencyFlag_SetsIsEmergencyActive()
    {
        var provider = new ManualScheduleProvider(() => [], () => true);
        var now = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.FromHours(2));

        var snapshot = await provider.GetScheduleAsync(now);

        Assert.True(snapshot.IsEmergencyActive);
        Assert.NotNull(snapshot.EmergencyMessage);
    }
}
