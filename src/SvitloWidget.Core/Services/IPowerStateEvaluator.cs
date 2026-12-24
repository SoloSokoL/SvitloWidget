using SvitloWidget.Core.Models;

namespace SvitloWidget.Core.Services;

public interface IPowerStateEvaluator
{
    PowerStatusSnapshot Evaluate(
        ScheduleSnapshot? schedule,
        DateTimeOffset now,
        TimeSpan warningThreshold);
}
