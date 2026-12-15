using SvitloTray.Core.Models;

namespace SvitloTray.Infrastructure.Notifications;

public interface INotificationService
{
    void NotifyTransition(PowerStatusSnapshot previous, PowerStatusSnapshot current, AppSettings settings);
    void ShowToast(string title, string body);
}
