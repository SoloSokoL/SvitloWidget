using SvitloTray.Core.Models;

namespace SvitloTray.Infrastructure.Settings;

public interface ISettingsService
{
    AppSettings Current { get; }
    event EventHandler<AppSettings>? SettingsChanged;

    AppSettings Load();
    void Save(AppSettings settings);
}
