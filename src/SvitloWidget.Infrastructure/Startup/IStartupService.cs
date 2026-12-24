namespace SvitloWidget.Infrastructure.Startup;

public interface IStartupService
{
    bool IsEnabled();
    void SetEnabled(bool enabled);
}
