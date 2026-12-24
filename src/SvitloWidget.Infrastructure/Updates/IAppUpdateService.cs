namespace SvitloWidget.Infrastructure.Updates;

public interface IAppUpdateService
{
    Task<bool> CheckAndApplyUpdateAsync(
        string ownerRepo,
        Version currentVersion,
        CancellationToken cancellationToken = default);
}
