using System.IO;

namespace SvitloWidget.App;

/// <summary>Tiny file logger: %LocalAppData%\SvitloWidget\log.txt (trimmed when it grows past ~200 KB).</summary>
internal static class Diag
{
    private static readonly object Gate = new();
    private static readonly string PathName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SvitloWidget", "log.txt");

    public static void Log(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
                var info = new FileInfo(PathName);
                if (info.Exists && info.Length > 200_000)
                {
                    info.Delete();
                }

                File.AppendAllText(PathName, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // logging must never break the app
        }
    }
}
