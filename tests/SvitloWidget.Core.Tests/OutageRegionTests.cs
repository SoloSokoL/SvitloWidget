using SvitloWidget.Core.Models;
using SvitloWidget.Core.Providers;
using Xunit;

namespace SvitloWidget.Core.Tests;

public sealed class OutageRegionTests
{
    [Fact]
    public void AllRegionsHaveUniqueIdsAndGroups()
    {
        Assert.Equal(OutageRegion.All.Count, OutageRegion.All.Select(r => r.Id).Distinct().Count());
        Assert.All(OutageRegion.All, r => Assert.NotEmpty(r.Groups));
        Assert.All(OutageRegion.All.Skip(1), r => Assert.StartsWith("https://", r.Url));
    }

    [Theory]
    [InlineData("kyiv", "1.2", "1.1")]
    [InlineData("dnipro", "7.2", "1.1")]
    [InlineData("kyiv", "42.1", "42.1")]
    [InlineData("odesa", "3.2", "3.2")]
    [InlineData("lviv", null, "1.1")]
    public void NormalizeGroup_FallsBackToFirstGroup(string id, string? group, string expected) =>
        Assert.Equal(expected, OutageRegion.Find(id).NormalizeGroup(group));

    [Fact]
    public void Parser_ReadsDtekStyleFeed()
    {
        const string json = """
            { "regionId": "kyiv", "fact": { "update": "19.12.2026 20:42", "data": {
              "1797631200": { "GPV11.1": { "1": "yes", "2": "no", "3": "no", "4": "first", "5": "yes" } } } } }
            """;
        var now = new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.FromHours(2));
        var snap = OeOutageDataParser.Parse(json, "ДТЕК • Київ", "11.1", now);
        var slot = Assert.Single(snap.Outages);
        Assert.Equal(1, slot.Start.Hour);
        Assert.Equal(TimeSpan.FromMinutes(150), slot.End - slot.Start);
    }
}
