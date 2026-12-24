using SvitloWidget.Core.Models;

namespace SvitloWidget.Core.Providers;

/// <summary>
/// Abstraction for any power outage schedule data source (mock, manual, or external APIs).
/// </summary>
public interface IPowerScheduleProvider
{
    string Name { get; }

    Task<ScheduleSnapshot> GetScheduleAsync(DateTimeOffset now, CancellationToken cancellationToken = default);
}
