using SvitloTray.Core.Models;

namespace SvitloTray.Core.Providers;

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
                var url = $"{_region.Url}?_={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
                using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

                _cached = OeOutageDataParser.Parse(json, _region.Name, group, now);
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
