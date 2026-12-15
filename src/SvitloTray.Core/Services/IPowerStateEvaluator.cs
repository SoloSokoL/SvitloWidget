using SvitloTray.Core.Models;

namespace SvitloTray.Core.Services;

public interface IPowerStateEvaluator
{
    PowerStatusSnapshot Evaluate(
        ScheduleSnapshot? schedule,
        DateTimeOffset now,
        TimeSpan warningThreshold);
}
