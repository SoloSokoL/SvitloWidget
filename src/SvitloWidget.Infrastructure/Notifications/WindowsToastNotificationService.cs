using System.Security;
using Microsoft.Win32;
using SvitloWidget.Core.Models;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace SvitloWidget.Infrastructure.Notifications;

/// <summary>
/// Sends native Windows 11 Toast notifications using an unpackaged HKCU AppUserModelId.
/// </summary>
public sealed class WindowsToastNotificationService : INotificationService
{
    private const string AppUserModelId = "SvitloWidget.App";
    private bool _aumidRegistered;

    public void NotifyTransition(PowerStatusSnapshot previous, PowerStatusSnapshot current, AppSettings settings)
    {
        if (!settings.NotificationsEnabled || previous.Kind == current.Kind)
        {
            return;
        }

        switch (current.Kind)
        {
            case PowerStatusKind.PowerOff when settings.NotifyOnOutageStart:
                ShowToast("Відключення електроенергії", current.StatusDetail ?? "Світла немає за графіком.");
                break;

            case PowerStatusKind.EmergencyOutage when settings.NotifyOnEmergency:
                ShowToast("Аварійне відключення!", current.StatusDetail ?? "Діють екстрені відключення.");
                break;

            case PowerStatusKind.PowerOnFar when settings.NotifyOnPowerRestored &&
                (previous.Kind is PowerStatusKind.PowerOff or PowerStatusKind.EmergencyOutage):
                ShowToast("Світло повернулось", current.StatusDetail ?? "Електропостачання відновлено.");
                break;
        }
    }

    public void ShowToast(string title, string body)
    {
        try
        {
            EnsureAppUserModelIdRegistered();

            var escapedTitle = SecurityElement.Escape(title) ?? string.Empty;
            var escapedBody = SecurityElement.Escape(body) ?? string.Empty;

            var toastXml = $"""
                <toast>
                    <visual>
                        <binding template="ToastGeneric">
                            <text>{escapedTitle}</text>
                            <text>{escapedBody}</text>
                        </binding>
                    </visual>
                </toast>
                """;

            var xmlDoc = new XmlDocument();
            xmlDoc.LoadXml(toastXml);

            var toast = new ToastNotification(xmlDoc);
            ToastNotificationManager.CreateToastNotifier(AppUserModelId).Show(toast);
        }
        catch
        {
            // Ignore notification failures in restricted or headless environments.
        }
    }

    private void EnsureAppUserModelIdRegistered()
    {
        if (_aumidRegistered)
        {
            return;
        }

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppUserModelId}");
            key?.SetValue("DisplayName", "SvitloWidget");
            _aumidRegistered = true;
        }
        catch
        {
            // Best-effort registration.
        }
    }
}
