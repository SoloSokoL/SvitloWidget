using System.IO;
using System.Text.Json;
using SvitloWidget.Core.Models;

namespace SvitloWidget.App;

/// <summary>Last downloaded schedule on disk, so the widget has data right after the PC starts.</summary>
internal static class ScheduleCache
{
    private sealed record Entry(string Key, ScheduleSnapshot Schedule);

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SvitloWidget", "schedule.json");

    public static ScheduleSnapshot? Load(string key)
    {
        try
        {
            if (!File.Exists(FilePath) || DateTime.UtcNow - File.GetLastWriteTimeUtc(FilePath) > TimeSpan.FromHours(12))
            {
                return null;
            }

            var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllBytes(FilePath));
            return entry?.Key == key && entry.Schedule?.Outages is not null ? entry.Schedule : null;
        }
        catch
        {
            return null; // a damaged cache is simply ignored
        }
    }

    public static void Save(string key, ScheduleSnapshot schedule)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllBytes(FilePath, JsonSerializer.SerializeToUtf8Bytes(new Entry(key, schedule)));
        }
        catch
        {
            // Best effort only.
        }
    }
}
