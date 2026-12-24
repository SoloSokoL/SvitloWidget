using System.Globalization;
using System.Text.Json;
using SvitloWidget.Core.Models;

namespace SvitloWidget.Core.Providers;

/// <summary>
/// Parsers for the operators' own APIs (Yasno and Prykarpattiaoblenergo). Both throw
/// <see cref="InvalidDataException"/> on missing or outdated data so the caller can use the backup feed.
/// </summary>
public static class DirectSourceParsers
{
    public static ScheduleSnapshot ParseYasno(JsonElement root, string regionName, string group, DateTimeOffset now)
    {
        if (!root.TryGetProperty(group, out var queue)) throw new InvalidDataException($"No queue {group}");

        var slots = new List<OutageSlot>();
        var emergency = false;
        var actual = false;
        foreach (var dayName in new[] { "today", "tomorrow" })
        {
            if (!queue.TryGetProperty(dayName, out var day)) continue;
            var date = DateTimeOffset.Parse(day.GetProperty("date").GetString()!, CultureInfo.InvariantCulture);
            if (date.Date < now.Date) continue;

            actual = true;
            var status = day.GetProperty("status").GetString();
            if (date.Date == now.Date) emergency = status == "EmergencyShutdowns";
            else if (status != "ScheduleApplies") continue; // tomorrow is not approved yet

            foreach (var slot in day.GetProperty("slots").EnumerateArray())
            {
                if (slot.GetProperty("type").GetString() != "Definite") continue;
                var start = date.AddMinutes(slot.GetProperty("start").GetInt32());
                var end = date.AddMinutes(slot.GetProperty("end").GetInt32());
                slots.Add(new OutageSlot(start, end));
            }
        }

        if (!actual) throw new InvalidDataException("Outdated schedule");
        return new ScheduleSnapshot($"{regionName} • {group}", now, Merge(slots), emergency,
            emergency ? "Екстрені відключення" : null);
    }

    public static ScheduleSnapshot ParsePrykarpattia(JsonElement root, string regionName, string group, DateTimeOffset now)
    {
        var slots = new List<OutageSlot>();
        var actual = false;
        foreach (var row in root.EnumerateArray())
        {
            var date = DateTime.ParseExact(row.GetProperty("eventDate").GetString()!, "dd.MM.yyyy", CultureInfo.InvariantCulture);
            if (date < now.Date) continue;

            actual = true;
            if (!row.GetProperty("queues").TryGetProperty(group, out var items)) continue;
            foreach (var item in items.EnumerateArray())
            {
                var start = At(date, item.GetProperty("from").GetString()!, now.Offset);
                var end = At(date, item.GetProperty("to").GetString()!, now.Offset);
                slots.Add(new OutageSlot(start, end > start ? end : end.AddDays(1)));
            }
        }

        if (!actual) throw new InvalidDataException("No current schedule");
        return new ScheduleSnapshot($"{regionName} • {group}", now, Merge(slots));
    }

    private static DateTimeOffset At(DateTime date, string time, TimeSpan offset)
    {
        var p = time.Split(':');
        var t = new TimeSpan(int.Parse(p[0], CultureInfo.InvariantCulture), int.Parse(p[1], CultureInfo.InvariantCulture), 0);
        return new DateTimeOffset(date + t, offset);
    }

    private static List<OutageSlot> Merge(List<OutageSlot> slots)
    {
        var result = new List<OutageSlot>();
        foreach (var s in slots.OrderBy(s => s.Start))
        {
            if (result.Count > 0 && s.Start <= result[^1].End)
            {
                if (s.End > result[^1].End) result[^1] = result[^1] with { End = s.End };
            }
            else result.Add(s);
        }

        return result;
    }
}
