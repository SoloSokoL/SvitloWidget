using System.Globalization;
using SvitloWidget.Core.Models;

namespace SvitloWidget.Core.Providers;

/// <summary>
/// Schedule provider backed by user-configured daily outage windows.
/// </summary>
public sealed class ManualScheduleProvider : IPowerScheduleProvider
{
    private readonly Func<IReadOnlyList<ManualOutageEntry>> _entriesAccessor;
    private readonly Func<bool> _emergencyAccessor;

    public ManualScheduleProvider(
        Func<IReadOnlyList<ManualOutageEntry>> entriesAccessor,
        Func<bool> emergencyAccessor)
    {
        _entriesAccessor = entriesAccessor;
        _emergencyAccessor = emergencyAccessor;
    }

    public string Name => "Ручний графік";

    public Task<ScheduleSnapshot> GetScheduleAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var entries = _entriesAccessor();
        var slots = new List<OutageSlot>();
        var baseDate = now.Date;

        // Materialize yesterday, today, and tomorrow so cross-midnight windows evaluate seamlessly.
        for (int dayOffset = -1; dayOffset <= 1; dayOffset++)
        {
            var date = baseDate.AddDays(dayOffset);
            foreach (var entry in entries)
            {
                if (!TimeOnly.TryParseExact(entry.StartTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var startTime) ||
                    !TimeOnly.TryParseExact(entry.EndTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var endTime))
                {
                    continue;
                }

                var start = new DateTimeOffset(date.Add(startTime.ToTimeSpan()), now.Offset);
                var endDate = endTime <= startTime ? date.AddDays(1) : date;
                var end = new DateTimeOffset(endDate.Add(endTime.ToTimeSpan()), now.Offset);

                if (end > start)
                {
                    slots.Add(new OutageSlot(start, end));
                }
            }
        }

        var ordered = slots.OrderBy(s => s.Start).ToList();
        var isEmergency = _emergencyAccessor();

        return Task.FromResult(new ScheduleSnapshot(
            SourceName: Name,
            RetrievedAt: now,
            Outages: ordered,
            IsEmergencyActive: isEmergency,
            EmergencyMessage: isEmergency ? "Аварійне відключення (ручний статус)" : null));
    }
}
