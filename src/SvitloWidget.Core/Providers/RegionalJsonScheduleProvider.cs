using SvitloWidget.Core.Models;

using System.Text.Json;
namespace SvitloWidget.Core.Providers;

/// <summary>Fetches and caches the schedule of one region from the open JSON feed.</summary>
public sealed class RegionalJsonScheduleProvider : IPowerScheduleProvider
{
    private readonly HttpClient _http;
    private readonly OutageRegion _region;
    private readonly Func<string> _groupAccessor;
    private readonly Func<TimeSpan> _intervalAccessor;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private ScheduleSnapshot? _cached;
    private string? _cachedGroup;
    private DateTimeOffset _lastFetch = DateTimeOffset.MinValue;

    public RegionalJsonScheduleProvider(HttpClient http, OutageRegion region, Func<string> groupAccessor, Func<TimeSpan> intervalAccessor)
    {
        _http = http;
        _region = region;
        _groupAccessor = groupAccessor;
        _intervalAccessor = intervalAccessor;
    }

    public string Name => _region.Name;

    public void InvalidateCache()
    {
        // Only forces a new download: the last good copy stays as a fallback when there is no internet.
        _lastFetch = DateTimeOffset.MinValue;
    }

    // The operator's own API first (when there is one), the GitHub feed as a backup.
    private async Task<ScheduleSnapshot> DownloadAsync(string group, DateTimeOffset now, CancellationToken token)
    {
        if (_region.DirectUrl is { } direct)
        {
            try
            {
                using var doc = await GetJsonAsync(direct.Replace("{group}", group), token).ConfigureAwait(false);
                return direct.Contains("yasno", StringComparison.Ordinal)
                    ? DirectSourceParsers.ParseYasno(doc.RootElement, _region.Name, group, now)
                    : DirectSourceParsers.ParsePrykarpattia(doc.RootElement, _region.Name, group, now);
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                // Fall through to the backup feed.
            }
        }

        using var backup = await GetJsonAsync($"{_region.Url}?_={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}", token).ConfigureAwait(false);
        return OeOutageDataParser.Parse(backup.RootElement, _region.Name, group, now);
    }

    // Parsed straight from the stream: no large temporary string for every refresh.
    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
    }

    public async Task<ScheduleSnapshot> GetScheduleAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var group = _region.NormalizeGroup(_groupAccessor());
        var interval = _intervalAccessor();
        bool Fresh() => _cached is not null && string.Equals(_cachedGroup, group, StringComparison.OrdinalIgnoreCase) && (now - _lastFetch) < interval;

        if (Fresh()) return _cached!;

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Fresh()) return _cached!;
            try
            {
                _cached = await DownloadAsync(group, now, cancellationToken).ConfigureAwait(false);
                _cachedGroup = group;
                _lastFetch = now;
                return _cached;
            }
            catch when (_cached is not null && string.Equals(_cachedGroup, group, StringComparison.OrdinalIgnoreCase))
            {
                _lastFetch = now - interval + TimeSpan.FromSeconds(15);
                return _cached;
            }
            catch
            {
                _lastFetch = now - interval + TimeSpan.FromSeconds(15);
                // No schedule at all: let the caller keep showing "loading" instead of a fake "power is on".
                throw;
            }
        }
        finally
        {
            _lock.Release();
        }
    }
}
