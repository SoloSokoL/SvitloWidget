using System.Diagnostics;
using System.Text.Json;

namespace SvitloTray.Infrastructure.Updates;

/// <summary>
/// Checks GitHub Releases for a newer SvitloTray-Setup.exe and installs it silently.
/// </summary>
public sealed class GitHubAutoUpdateService : IAppUpdateService
{
    private readonly HttpClient _httpClient;

    public GitHubAutoUpdateService(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<bool> CheckAndApplyUpdateAsync(
        string ownerRepo,
        Version currentVersion,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ownerRepo) || !ownerRepo.Contains('/'))
        {
            return false;
        }

        try
        {
            var apiUrl = $"https://api.github.com/repos/{ownerRepo.Trim()}/releases/latest";
            using var response = await _httpClient.GetAsync(apiUrl, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

            var root = doc.RootElement;
            var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
            if (!TryParseReleaseVersion(tagName, out var latestVersion) || latestVersion <= currentVersion)
            {
                return false;
            }

            var installerUrl = FindInstallerAssetUrl(root);
            if (string.IsNullOrWhiteSpace(installerUrl))
            {
                return false;
            }

            var tempInstallerPath = Path.Combine(
                Path.GetTempPath(),
                $"SvitloWidget-Setup-{latestVersion}.exe");

            await using (var downloadStream = await _httpClient.GetStreamAsync(installerUrl, cancellationToken).ConfigureAwait(false))
            await using (var fileStream = File.Create(tempInstallerPath))
            {
                await downloadStream.CopyToAsync(fileStream, cancellationToken).ConfigureAwait(false);
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = tempInstallerPath,
                Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS",
                UseShellExecute = true
            });

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryParseReleaseVersion(string? tagName, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(tagName))
        {
            return false;
        }

        var normalized = tagName.Trim().TrimStart('v', 'V');
        var dashIndex = normalized.IndexOf('-');
        if (dashIndex > 0)
        {
            normalized = normalized[..dashIndex];
        }

        return Version.TryParse(normalized, out version!);
    }

    private static string? FindInstallerAssetUrl(JsonElement releaseRoot)
    {
        if (!releaseRoot.TryGetProperty("assets", out var assets) ||
            assets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
            var url = asset.TryGetProperty("browser_download_url", out var urlProp) ? urlProp.GetString() : null;
            if (!string.IsNullOrWhiteSpace(name) &&
                !string.IsNullOrWhiteSpace(url) &&
                name.EndsWith("Setup.exe", StringComparison.OrdinalIgnoreCase))
            {
                return url;
            }
        }

        return null;
    }
}
