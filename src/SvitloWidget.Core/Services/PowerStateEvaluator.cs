using SvitloWidget.Core.Models;

namespace SvitloWidget.Core.Services;

/// <summary>
/// Converts a <see cref="ScheduleSnapshot"/> at a given timestamp into a <see cref="PowerStatusSnapshot"/>
/// with ring progress, color state, and countdown timer.
/// </summary>
public sealed class PowerStateEvaluator : IPowerStateEvaluator
{
    private static readonly TimeSpan DefaultOnWindow = TimeSpan.FromHours(4);

    /// <summary>Below this the indicator turns red (yellow starts at the warning threshold, 1 h in the app).</summary>
    public static readonly TimeSpan ImminentThreshold = TimeSpan.FromMinutes(10);

    public PowerStatusSnapshot Evaluate(
        ScheduleSnapshot? schedule,
        DateTimeOffset now,
        TimeSpan warningThreshold)
    {
        if (schedule is null)
        {
            return PowerStatusSnapshot.Empty("Невідомо");
        }

        var ordered = schedule.Outages
            .Where(o => o.End > o.Start)
            .OrderBy(o => o.Start)
            .ToList();

        // Back-to-back slots (e.g. 22:00-00:00 and 00:00-02:00) are one outage for the countdown.
        for (var i = ordered.Count - 1; i > 0; i--)
        {
            var (first, second) = (ordered[i - 1], ordered[i]);
            if (first.Kind == second.Kind && second.Start <= first.End)
            {
                ordered[i - 1] = first with { End = first.End > second.End ? first.End : second.End };
                ordered.RemoveAt(i);
            }
        }

        var activeOutage = ordered.FirstOrDefault(o => o.Contains(now));
        var nextOutage = ordered.FirstOrDefault(o => o.Start > now);

        if (schedule.IsEmergencyActive || activeOutage?.Kind == OutageSlotKind.Emergency)
        {
            TimeSpan? remainingEmergency = activeOutage is not null ? activeOutage.End - now : null;
            return new PowerStatusSnapshot(
                Kind: PowerStatusKind.EmergencyOutage,
                RingProgress: 1.0,
                TimeUntilNextChange: remainingEmergency,
                NextChangeAt: activeOutage?.End,
                ActiveOutage: activeOutage,
                NextOutage: nextOutage,
                SourceName: schedule.SourceName,
                StatusTitle: "Аварійне відключення",
                StatusDetail: schedule.EmergencyMessage ?? "Діють екстрені відключення поза графіком");
        }

        if (activeOutage is not null)
        {
            var remaining = activeOutage.End - now;
            var total = activeOutage.Duration;
            var progress = total > TimeSpan.Zero
                ? Math.Clamp(remaining.TotalSeconds / total.TotalSeconds, 0.0, 1.0)
                : 0.0;

            return new PowerStatusSnapshot(
                Kind: PowerStatusKind.PowerOff,
                RingProgress: progress,
                TimeUntilNextChange: remaining,
                NextChangeAt: activeOutage.End,
                ActiveOutage: activeOutage,
                NextOutage: nextOutage,
                SourceName: schedule.SourceName,
                StatusTitle: "Світла немає",
                StatusDetail: $"Очікується відновлення о {activeOutage.End:HH:mm}");
        }

        if (nextOutage is not null)
        {
            var timeUntilOutage = nextOutage.Start - now;
            var previousOutageEnd = ordered
                .Where(o => o.End <= now)
                .Select(o => (DateTimeOffset?)o.End)
                .LastOrDefault();

            var totalWindow = previousOutageEnd.HasValue && nextOutage.Start > previousOutageEnd.Value
                ? nextOutage.Start - previousOutageEnd.Value
                : DefaultOnWindow;

            var progress = totalWindow > TimeSpan.Zero
                ? Math.Clamp(timeUntilOutage.TotalSeconds / totalWindow.TotalSeconds, 0.0, 1.0)
                : 1.0;

            var isImminent = timeUntilOutage <= ImminentThreshold;
            var isApproaching = isImminent || timeUntilOutage <= warningThreshold;

            return new PowerStatusSnapshot(
                Kind: isImminent
                    ? PowerStatusKind.OutageImminent
                    : isApproaching ? PowerStatusKind.OutageApproaching : PowerStatusKind.PowerOnFar,
                RingProgress: progress,
                TimeUntilNextChange: timeUntilOutage,
                NextChangeAt: nextOutage.Start,
                ActiveOutage: null,
                NextOutage: nextOutage,
                SourceName: schedule.SourceName,
                StatusTitle: isApproaching ? "Відключення наближається" : "Світло є",
                StatusDetail: $"Наступне відключення: {nextOutage.Start:HH:mm}–{nextOutage.End:HH:mm}");
        }

        return new PowerStatusSnapshot(
            Kind: PowerStatusKind.PowerOnFar,
            RingProgress: 1.0,
            TimeUntilNextChange: null,
            NextChangeAt: null,
            ActiveOutage: null,
            NextOutage: null,
            SourceName: schedule.SourceName,
            StatusTitle: "Світло є",
            StatusDetail: "Запланованих відключень немає");
    }
}
