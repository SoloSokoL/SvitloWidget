using SvitloWidget.Core.Providers;
using Xunit;

namespace SvitloWidget.Core.Tests;

public sealed class LvivOblenergoHtmlParserTests
{
    private const string SampleMenusJson = """
        {
          "hydra:member": [
            {
              "id": 9,
              "type": "photo-grafic",
              "menuItems": [
                {
                  "id": 238,
                  "name": "Today",
                  "rawHtml": "<div><p><b>Графік погодинних відключень на 11.12.2026</b></p>\n<p><b>Інформація станом на 11:13 11.12.2026</b></p>\n<p>Група 1.1. Електроенергія є.</p>\n<p>Група 2.1. Електроенергії немає з 14:00 до 17:30.</p>\n<p>Група 4.1. Електроенергії немає з 06:30 до 07:30, з 17:30 до 20:00.</p>\n<p>Група 6.2. Електроенергії немає з 22:00 до 24:00.</p>\n</div>"
                },
                {
                  "id": 241,
                  "name": "Arhiv",
                  "children": []
                }
              ]
            }
          ]
        }
        """;

    private readonly DateTimeOffset _now = new(2026, 12, 11, 12, 0, 0, TimeSpan.FromHours(2));

    [Fact]
    public void ParseMenusJson_GroupWithPowerOnAllDay_ReturnsEmptyOutages()
    {
        var snapshot = LvivOblenergoHtmlParser.ParseMenusJson(SampleMenusJson, "1.1", _now);

        Assert.Empty(snapshot.Outages);
        Assert.False(snapshot.IsEmergencyActive);
        Assert.Contains("11:13 11.12.2026", snapshot.SourceName);
    }

    [Fact]
    public void ParseMenusJson_GroupWithMultipleOutages_ParsesAllIntervals()
    {
        var snapshot = LvivOblenergoHtmlParser.ParseMenusJson(SampleMenusJson, "4.1", _now);

        Assert.Equal(2, snapshot.Outages.Count);
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 6, 30, 0, TimeSpan.FromHours(2)), snapshot.Outages[0].Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 7, 30, 0, TimeSpan.FromHours(2)), snapshot.Outages[0].End);
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 17, 30, 0, TimeSpan.FromHours(2)), snapshot.Outages[1].Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 20, 0, 0, TimeSpan.FromHours(2)), snapshot.Outages[1].End);
    }

    [Fact]
    public void ParseMenusJson_EndTime2400_ParsesAsNextDayMidnight()
    {
        var snapshot = LvivOblenergoHtmlParser.ParseMenusJson(SampleMenusJson, "6.2", _now);

        Assert.Single(snapshot.Outages);
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 22, 0, 0, TimeSpan.FromHours(2)), snapshot.Outages[0].Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 0, 0, 0, TimeSpan.FromHours(2)), snapshot.Outages[0].End);
    }
}
