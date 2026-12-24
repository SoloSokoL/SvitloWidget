using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using SvitloWidget.Core.Models;

namespace SvitloWidget.Core.Providers;

/// <summary>
/// Parses the JSON/HTML payload from https://api.loe.lviv.ua/api/menus?page=1&type=photo-grafic.
/// </summary>
public static partial class LvivOblenergoHtmlParser
{
    public static readonly IReadOnlyList<string> SupportedGroups =
    [
        "1.1", "1.2",
        "2.1", "2.2",
        "3.1", "3.2",
        "4.1", "4.2",
        "5.1", "5.2",
        "6.1", "6.2"
    ];

    public static ScheduleSnapshot ParseMenusJson(string json, string queueGroup, DateTimeOffset now)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("hydra:member", out var members) ||
            members.ValueKind != JsonValueKind.Array)
        {
            return new ScheduleSnapshot("Львівобленерго", now, []);
        }

        var outages = new List<OutageSlot>();
        string? updatedLabel = null;
        var isEmergency = false;
        string? emergencyMessage = null;

        foreach (var menu in members.EnumerateArray())
        {
            if (!menu.TryGetProperty("menuItems", out var items) ||
                items.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var item in items.EnumerateArray())
            {
                var itemName = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                if (string.Equals(itemName, "Arhiv", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var rawHtml = GetFirstNonEmptyString(item, "rawHtml", "rawMobileHtml", "description");
                if (string.IsNullOrWhiteSpace(rawHtml))
                {
                    continue;
                }

                var plainText = StripHtml(rawHtml);
                var scheduleDate = ExtractScheduleDate(plainText, itemName, now);
                updatedLabel ??= ExtractUpdatedLabel(plainText);

                if (ContainsEmergencyKeywords(plainText))
                {
                    isEmergency = true;
                    emergencyMessage ??= "Оператор повідомив про аварійні/екстрені відключення";
                }

                outages.AddRange(ExtractGroupOutages(plainText, queueGroup, scheduleDate, now.Offset));
            }
        }

        var ordered = outages
            .Distinct()
            .OrderBy(o => o.Start)
            .ToList();

        var sourceName = string.IsNullOrWhiteSpace(updatedLabel)
            ? $"Львівобленерго (Група {queueGroup})"
            : $"Львівобленерго • {queueGroup} (станом на {updatedLabel})";

        return new ScheduleSnapshot(
            SourceName: sourceName,
            RetrievedAt: now,
            Outages: ordered,
            IsEmergencyActive: isEmergency,
            EmergencyMessage: emergencyMessage);
    }

    private static string? GetFirstNonEmptyString(JsonElement element, params string[] propertyNames)
    {
        foreach (var name in propertyNames)
        {
            if (element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
            {
                var value = prop.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static string StripHtml(string html)
    {
        var withNewlines = BreakTagsRegex().Replace(html, "\n");
        var stripped = HtmlTagRegex().Replace(withNewlines, string.Empty);
        return WebUtility.HtmlDecode(stripped);
    }

    private static DateTime ExtractScheduleDate(string text, string? itemName, DateTimeOffset now)
    {
        var match = ScheduleDateRegex().Match(text);
        if (match.Success &&
            DateTime.TryParseExact(match.Groups[1].Value, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return parsed.Date;
        }

        if (string.Equals(itemName, "Tomorrow", StringComparison.OrdinalIgnoreCase))
        {
            return now.Date.AddDays(1);
        }

        return now.Date;
    }

    private static string? ExtractUpdatedLabel(string text)
    {
        var match = UpdatedAtRegex().Match(text);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static bool ContainsEmergencyKeywords(string text)
    {
        return text.Contains("аварійн", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("екстрені", StringComparison.OrdinalIgnoreCase) ||
               Regex.IsMatch(text, @"\bГАВ\b", RegexOptions.IgnoreCase);
    }

    private static IEnumerable<OutageSlot> ExtractGroupOutages(
        string plainText,
        string queueGroup,
        DateTime scheduleDate,
        TimeSpan offset)
    {
        var escapedGroup = Regex.Escape(queueGroup);
        var groupLineRegex = new Regex(
            $@"Група\s+{escapedGroup}\b[^\r\n]*",
            RegexOptions.IgnoreCase);

        var lineMatch = groupLineRegex.Match(plainText);
        if (!lineMatch.Success)
        {
            yield break;
        }

        var line = lineMatch.Value;
        foreach (Match rangeMatch in TimeRangeRegex().Matches(line))
        {
            if (!TryParseEndpoint(scheduleDate, rangeMatch.Groups[1].Value, offset, out var start) ||
                !TryParseEndpoint(scheduleDate, rangeMatch.Groups[2].Value, offset, out var end))
            {
                continue;
            }

            if (end <= start)
            {
                end = end.AddDays(1);
            }

            yield return new OutageSlot(start, end, OutageSlotKind.Scheduled);
        }
    }

    private static bool TryParseEndpoint(
        DateTime date,
        string hhmm,
        TimeSpan offset,
        out DateTimeOffset result)
    {
        if (hhmm == "24:00")
        {
            result = new DateTimeOffset(date.AddDays(1), offset);
            return true;
        }

        if (TimeOnly.TryParseExact(hhmm, ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            result = new DateTimeOffset(date.Add(time.ToTimeSpan()), offset);
            return true;
        }

        result = default;
        return false;
    }

    [GeneratedRegex(@"</(?:p|div|li|br|tr)>|<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BreakTagsRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"Графік погодинних відключень на\s+(\d{2}\.\d{2}\.\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex ScheduleDateRegex();

    [GeneratedRegex(@"Інформація станом на\s+(\d{2}:\d{2}\s+\d{2}\.\d{2}\.\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex UpdatedAtRegex();

    [GeneratedRegex(@"з\s+(\d{1,2}:\d{2})\s+до\s+(\d{1,2}:\d{2})", RegexOptions.IgnoreCase)]
    private static partial Regex TimeRangeRegex();
}
