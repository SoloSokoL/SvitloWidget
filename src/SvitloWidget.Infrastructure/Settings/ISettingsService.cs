using SvitloWidget.Core.Models;

namespace SvitloWidget.Infrastructure.Settings;

public interface ISettingsService
{
    AppSettings Current { get; }
    event EventHandler<AppSettings>? SettingsChanged;

    AppSettings Load();
    void Save(AppSettings settings);
}
