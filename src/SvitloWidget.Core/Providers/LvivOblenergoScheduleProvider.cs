using SvitloWidget.Core.Models;

namespace SvitloWidget.Core.Providers;

/// <summary>
/// Fetches and caches live hourly outage schedules from Lvivoblenergo's official menu endpoint.
/// </summary>
public sealed class LvivOblenergoScheduleProvider : IPowerScheduleProvider
{
    public const string DefaultEndpointUrl = "https://api.loe.lviv.ua/api/menus?page=1&type=photo-grafic";

    private readonly HttpClient _httpClient;
    private readonly Func<string> _queueGroupAccessor;
    private readonly Func<TimeSpan> _refreshIntervalAccessor;
    private readonly string _endpointUrl;

    private ScheduleSnapshot? _cachedSnapshot;
    private string? _cachedGroup;
    private DateTimeOffset _lastFetchAt = DateTimeOffset.MinValue;
    private readonly SemaphoreSlim _fetchLock = new(1, 1);

    public LvivOblenergoScheduleProvider(
        HttpClient httpClient,
        Func<string> queueGroupAccessor,
        Func<TimeSpan> refreshIntervalAccessor,
        string endpointUrl = DefaultEndpointUrl)
    {
        _httpClient = httpClient;
        _queueGroupAccessor = queueGroupAccessor;
        _refreshIntervalAccessor = refreshIntervalAccessor;
        _endpointUrl = endpointUrl;
    }

    public string Name => "Львівобленерго";

    public void InvalidateCache()
    {
        // Only forces a new download: the last good copy stays as a fallback when there is no internet.
        _lastFetchAt = DateTimeOffset.MinValue;
    }

    public async Task<ScheduleSnapshot> GetScheduleAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var group = _queueGroupAccessor();
        var interval = _refreshIntervalAccessor();

        if (_cachedSnapshot is not null &&
            string.Equals(_cachedGroup, group, StringComparison.OrdinalIgnoreCase) &&
            (now - _lastFetchAt) < interval)
        {
            return _cachedSnapshot;
        }

        await _fetchLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cachedSnapshot is not null &&
                string.Equals(_cachedGroup, group, StringComparison.OrdinalIgnoreCase) &&
                (now - _lastFetchAt) < interval)
            {
                return _cachedSnapshot;
            }

            try
            {
                // The API sits behind a CDN cache (up to ~2 h): a unique query value + no-cache forces a fresh copy.
                var separator = _endpointUrl.Contains('?') ? '&' : '?';
                var freshUrl = $"{_endpointUrl}{separator}_={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
                using var request = new HttpRequestMessage(HttpMethod.Get, freshUrl);
                request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
                using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var parsed = LvivOblenergoHtmlParser.ParseMenusJson(json, group, now);

                _cachedSnapshot = parsed;
                _cachedGroup = group;
                _lastFetchAt = now;
                return parsed;
            }
            catch when (_cachedSnapshot is not null && string.Equals(_cachedGroup, group, StringComparison.OrdinalIgnoreCase))
            {
                _lastFetchAt = now - interval + TimeSpan.FromSeconds(15);
                // Keep showing the last known schedule if a transient network error occurs.
                return _cachedSnapshot;
            }
            catch
            {
                _lastFetchAt = now - interval + TimeSpan.FromSeconds(15);
                // No schedule at all: let the caller keep showing "loading" instead of a fake "power is on".
                throw;
            }
        }
        finally
        {
            _fetchLock.Release();
        }
    }
}
