using System.Text.Json;
using System.Text.Json.Serialization;
using SvitloTray.Core.Models;

namespace SvitloTray.Infrastructure.Settings;

public sealed class JsonSettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _settingsFilePath;

    public JsonSettingsService(string? settingsFilePath = null)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _settingsFilePath = settingsFilePath ?? Path.Combine(appData, "SvitloWidget", "settings.json");
        Current = Load();
    }

    public AppSettings Current { get; private set; }

    public event EventHandler<AppSettings>? SettingsChanged;

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsFilePath))
            {
                var json = File.ReadAllText(_settingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);
                if (loaded is not null)
                {
                    Normalize(loaded);
                    Current = loaded;
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults if the file is corrupted or unreadable.
        }

        var defaults = CreateDefaults();
        Current = defaults;
        return defaults;
    }

    public void Save(AppSettings settings)
    {
        Normalize(settings);
        var directory = Path.GetDirectoryName(_settingsFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(settings, SerializerOptions);
        File.WriteAllText(_settingsFilePath, json);
        Current = settings;
        SettingsChanged?.Invoke(this, settings);
    }

    private static AppSettings CreateDefaults() => new()
    {
        ManualOutages =
        [
            new ManualOutageEntry { StartTime = "10:00", EndTime = "14:00" },
            new ManualOutageEntry { StartTime = "18:00", EndTime = "22:00" }
        ]
    };

    private static void Normalize(AppSettings settings)
    {
        settings.WarningMinutes = (settings.WarningMinutes ?? [])
            .Where(m => m is >= 1 and <= 720)
            .Distinct()
            .OrderByDescending(m => m)
            .ToList();
        settings.ManualOutages ??= [];

        settings.WidgetSizeDip = Math.Clamp(settings.WidgetSizeDip, 16, 48);
    }
}
