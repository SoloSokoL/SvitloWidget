namespace SvitloTray.Infrastructure.Startup;

public interface IStartupService
{
    bool IsEnabled();
    void SetEnabled(bool enabled);
}
