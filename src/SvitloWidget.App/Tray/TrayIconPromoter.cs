using System.IO;
using Microsoft.Win32;

namespace SvitloWidget.App.Tray;

/// <summary>
/// Windows 11 keeps the "show icon on taskbar" switch in
/// HKCU\Control Panel\NotifyIconSettings\*\IsPromoted (undocumented, but works).
/// We set it once, so a user who later hides the icon is not overridden on every start.
/// </summary>
public static class TrayIconPromoter
{
    private const string AppKeyPath = @"Software\SvitloWidget";
    private const string DoneFlagName = "TrayIconPromoted";

    public static async Task PromoteOnceAsync()
    {
        if (IsAlreadyDone())
        {
            return;
        }

        // The registry entry appears a moment after the icon is first shown.
        for (var attempt = 0; attempt < 8; attempt++)
        {
            await Task.Delay(1000);
            if (TryPromote())
            {
                MarkDone();
                return;
            }
        }
    }

    private static bool TryPromote()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                return false;
            }

            var fileName = Path.GetFileName(exe);
            using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings", writable: true);
            if (root is null)
            {
                return false;
            }

            var found = false;
            foreach (var name in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(name, writable: true);
                if (key?.GetValue("ExecutablePath") is not string path)
                {
                    continue;
                }

                // The path may use a known-folder GUID, so also compare by file name.
                if (string.Equals(path, exe, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase))
                {
                    key.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                    found = true;
                }
            }

            return found;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsAlreadyDone()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AppKeyPath);
            return key?.GetValue(DoneFlagName) is int v && v == 1;
        }
        catch
        {
            return false;
        }
    }

    private static void MarkDone()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(AppKeyPath);
            key.SetValue(DoneFlagName, 1, RegistryValueKind.DWord);
        }
        catch
        {
            // best effort
        }
    }
}
