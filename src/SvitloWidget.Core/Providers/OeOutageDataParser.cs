using System.Globalization;
using System.Text.Json;
using SvitloWidget.Core.Models;

namespace SvitloWidget.Core.Providers;

/// <summary>
/// Parses the open "OE_OUTAGE_DATA" JSON: fact.data[dayEpoch]["GPV1.1"][hour 1..24] = yes | no | first | second | maybe...
/// "first"/"second" = power is off during the first/second half of that hour. "maybe" values are treated as power on.
/// </summary>
public static class OeOutageDataParser
{
    public static ScheduleSnapshot Parse(string json, string regionName, string queueGroup, DateTimeOffset now)
    {
        using var doc = JsonDocument.Parse(json);
        return Parse(doc.RootElement, regionName, queueGroup, now);
    }

    public static ScheduleSnapshot Parse(JsonElement root, string regionName, string queueGroup, DateTimeOffset now)
    {
        var halves = new List<(DateTimeOffset Start, bool Off)>();
        string? updated = null;

        if (root.TryGetProperty("fact", out var fact) &&
            fact.TryGetProperty("data", out var days) && days.ValueKind == JsonValueKind.Object)
        {
            if (fact.TryGetProperty("update", out var upd) && upd.ValueKind == JsonValueKind.String)
            {
                updated = upd.GetString();
            }

            var key = $"GPV{queueGroup}";
            foreach (var day in days.EnumerateObject())
            {
                if (!long.TryParse(day.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var epoch) ||
                    !day.Value.TryGetProperty(key, out var hours) || hours.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                // Some feeds stamp the day at 00:00 UTC, others at 00:00 Kyiv: the local calendar date is the same for both.
                var date = DateTimeOffset.FromUnixTimeSeconds(epoch).ToOffset(now.Offset).Date;
                foreach (var h in hours.EnumerateObject())
                {
                    if (!int.TryParse(h.Name, out var hour) || hour is < 1 or > 24)
                    {
                        continue;
                    }

                    var value = h.Value.GetString() ?? "yes";
                    var start = new DateTimeOffset(date.AddHours(hour - 1), now.Offset);
                    halves.Add((start, value is "no" or "first"));
                    halves.Add((start.AddMinutes(30), value is "no" or "second"));
                }
            }
        }

        var slots = new List<OutageSlot>();
        foreach (var half in halves.Where(x => x.Off).OrderBy(x => x.Start))
        {
            var end = half.Start.AddMinutes(30);
            if (slots.Count > 0 && slots[^1].End == half.Start)
            {
                slots[^1] = slots[^1] with { End = end };
            }
            else
            {
                slots.Add(new OutageSlot(half.Start, end, OutageSlotKind.Scheduled));
            }
        }

        var name = string.IsNullOrWhiteSpace(updated)
            ? $"{regionName} • {queueGroup}"
            : $"{regionName} • {queueGroup} (станом на {updated})";
        return new ScheduleSnapshot(name, now, slots);
    }
}
