using Microsoft.Extensions.Options;
using WoWForeverAh.Models;

namespace WoWForeverAh.Services;

/// <summary>
/// Polls the Umbral Market API on a timer (and on demand via <see cref="TriggerRefresh"/>):
///  1. resolves the configured houses from /houses,
///  2. fetches the full item scan per house and stores it,
///  3. seeds a starter watchlist (top consumables) on first run,
///  4. backfills hourly (7d) and daily (all) history for watched items.
/// </summary>
public sealed class FetcherService : BackgroundService
{
    private const int SeedWatchlistSize = 8;
    private const int BackfillMinIntervalSeconds = 20 * 60; // don't re-backfill the same item sooner

    private readonly UmbralClient _umbral;
    private readonly AhDatabase _db;
    private readonly AhOptions _options;
    private readonly ILogger<FetcherService> _log;
    private int _refreshRequested; // 0/1 flag set by TriggerRefresh

    public FetcherService(UmbralClient umbral, AhDatabase db, IOptions<AhOptions> options, ILogger<FetcherService> log)
    {
        _umbral = umbral;
        _db = db;
        _options = options.Value;
        _log = log;
    }

    /// <summary>Ask the loop to poll immediately (used by POST /api/refresh).</summary>
    public void TriggerRefresh() => Interlocked.Exchange(ref _refreshRequested, 1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _log.LogInformation("Fetcher starting: region={Region} sets={Sets} poll={Poll}min",
            _options.Region, string.Join(",", _options.Sets), _options.PollMinutes);

        await SafeEnsureHousesAsync(stoppingToken);
        await SafePollAllAsync(stoppingToken);
        SeedWatchlist();
        _ = Task.Run(() => SafeBackfillAllAsync(stoppingToken), CancellationToken.None);

        var pollInterval = TimeSpan.FromMinutes(Math.Max(5, _options.PollMinutes));
        var nextDue = DateTimeOffset.UtcNow.Add(pollInterval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }

            var manual = Interlocked.Exchange(ref _refreshRequested, 0) == 1;
            if (!manual && DateTimeOffset.UtcNow < nextDue) continue;

            nextDue = DateTimeOffset.UtcNow.Add(pollInterval);
            if (manual) _log.LogInformation("Manual refresh triggered");
            await SafeEnsureHousesAsync(stoppingToken);
            await SafePollAllAsync(stoppingToken);
            await SafeBackfillAllAsync(stoppingToken);
        }
    }

    // ---------------------------------------------------------------------
    // Houses
    // ---------------------------------------------------------------------

    private async Task SafeEnsureHousesAsync(CancellationToken ct)
    {
        try
        {
            var houses = await _umbral.GetHousesAsync(_options.Region, ct);
            _db.SaveHouses(houses);

            var resolved = _db.GetResolvedHouses(_options);
            if (resolved.Count == 0)
            {
                _log.LogWarning("No houses resolved for region {Region} sets {Sets}", _options.Region, string.Join(",", _options.Sets));
                return;
            }

            if (!resolved.Any(h => h.Id == _options.DefaultHouse))
            {
                _log.LogWarning("DefaultHouse {House} not among resolved houses; falling back to {Fallback}",
                    _options.DefaultHouse, resolved[0].Name);
                _db.SetMeta("default_house", resolved[0].Id.ToString());
            }
            _log.LogInformation("Resolved houses: {Houses}", string.Join(", ", resolved.Select(h => $"{h.Id}={h.Name}")));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // shutdown
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Failed to resolve houses");
        }
    }

    /// <summary>House ids to poll: resolved houses, defaulting to the configured one.</summary>
    public List<HouseInfo> HousesToPoll()
    {
        var resolved = _db.GetResolvedHouses(_options);
        return resolved.Count > 0 ? resolved : [];
    }

    public int ResolveDefaultHouse()
    {
        var meta = _db.GetMeta("default_house");
        if (int.TryParse(meta, out var house)) return house;
        var houses = HousesToPoll();
        // Prefer the configured default when it is one of the resolved houses.
        if (houses.Any(h => h.Id == _options.DefaultHouse)) return _options.DefaultHouse;
        return houses.Count > 0 ? houses[0].Id : _options.DefaultHouse;
    }

    // ---------------------------------------------------------------------
    // Scans
    // ---------------------------------------------------------------------

    private async Task SafePollAllAsync(CancellationToken ct)
    {
        var houses = HousesToPoll();
        if (houses.Count == 0)
        {
            _log.LogWarning("Nothing to poll (no houses resolved yet)");
            return;
        }

        foreach (var house in houses)
        {
            try
            {
                var response = await _umbral.GetItemsAsync(_options.Region, house.Set, house.Faction, ct);
                var rows = MapRows(response);
                _db.SaveScan(house.Id, response.Ts, rows);
                _log.LogInformation("Polled house {House} ({Name}): {Count} rows, snapshot ts={Ts}",
                    house.Id, house.Name, rows.Count, response.Ts);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Failed to poll house {House} ({Name})", house.Id, house.Name);
            }
        }
    }

    private List<ItemRow> MapRows(UmbralItemsResponse response)
    {
        var idx = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < response.Fields.Length; i++)
            idx[response.Fields[i]] = i;

        var rows = new List<ItemRow>(response.Rows.Length);
        foreach (var raw in response.Rows)
        {
            // Defensive: skip rows shorter than the field list.
            if (raw.Length < response.Fields.Length) continue;
            rows.Add(ItemRow.From(raw, idx));
        }
        return rows;
    }

    // ---------------------------------------------------------------------
    // Watchlist seeding
    // ---------------------------------------------------------------------

    private void SeedWatchlist()
    {
        try
        {
            if (_db.GetWatchlistIds().Count > 0) return;

            var house = ResolveDefaultHouse();
            var top = _db.TopConsumables(house, SeedWatchlistSize);
            foreach (var (id, name) in top)
                _db.AddWatchlist(id, name);

            if (top.Count > 0)
                _log.LogInformation("Seeded starter watchlist with {Count} consumables for house {House}", top.Count, house);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Failed to seed watchlist");
        }
    }

    // ---------------------------------------------------------------------
    // History backfill
    // ---------------------------------------------------------------------

    private async Task SafeBackfillAllAsync(CancellationToken ct)
    {
        try
        {
            var houses = HousesToPoll();
            var watched = _db.GetWatchlistIds();
            if (houses.Count == 0 || watched.Count == 0) return;

            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var house in houses)
            {
                foreach (var itemId in watched)
                {
                    if (ct.IsCancellationRequested) return;

                    var metaKey = $"backfill_{house.Id}_{itemId}";
                    var last = _db.GetMeta(metaKey);
                    if (last is not null && long.TryParse(last, out var lastTs) && now - lastTs < BackfillMinIntervalSeconds)
                        continue;

                    await BackfillItemAsync(house.Id, itemId, ct);
                    _db.SetMeta(metaKey, now.ToString());
                    await Task.Delay(150, ct); // gentle on the 200 req/min limit
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // shutdown
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "History backfill failed");
        }
    }

    private async Task BackfillItemAsync(int house, int itemId, CancellationToken ct)
    {
        // Hourly: 7 days.
        var maxHourly = _db.MaxHourlyTs(house, itemId) ?? 0;
        var hourly = await _umbral.GetHistoryAsync(itemId, _options.Region, house, "7d", ct);
        var hourlyPoints = MapHistory(hourly).Where(p => p.Ts > maxHourly).ToList();
        if (hourlyPoints.Count > 0)
            _db.UpsertHourlyMany(house, itemId, hourlyPoints);

        // Daily: everything Umbral has (up to 90 days).
        var maxDaily = _db.MaxDailyDay(house, itemId) ?? 0;
        var daily = await _umbral.GetHistoryAsync(itemId, _options.Region, house, "all", ct);
        var dailyPoints = MapHistory(daily).Where(p => p.Ts > maxDaily).ToList();
        if (dailyPoints.Count > 0)
            _db.UpsertDailyMany(house, itemId, dailyPoints);

        _log.LogDebug("Backfilled item {ItemId} house {House}: {Hourly} hourly + {Daily} daily points",
            itemId, house, hourlyPoints.Count, dailyPoints.Count);
    }

    /// <summary>Maps /history rows by field name (ts, minp, mkt, med, qty).</summary>
    private static List<HistoryPoint> MapHistory(UmbralHistoryResponse response)
    {
        var idx = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < response.Fields.Length; i++)
            idx[response.Fields[i]] = i;

        var points = new List<HistoryPoint>(response.Points.Length);
        foreach (var raw in response.Points)
        {
            if (raw.Length <= idx["ts"]) continue;
            long Num(string key) =>
                idx.TryGetValue(key, out var i) && i < raw.Length && raw[i].ValueKind == System.Text.Json.JsonValueKind.Number
                    ? raw[i].GetInt64()
                    : 0;
            points.Add(new HistoryPoint(Num("ts"), Num("minp"), Num("mkt"), Num("med"), Num("qty")));
        }
        return points;
    }

    /// <summary>Fetch history for one item/house/period on demand (used by the API when the DB is stale).</summary>
    public async Task<(string Res, List<HistoryPoint> Points)> FetchHistoryAsync(int itemId, int house, string period, CancellationToken ct)
    {
        var response = await _umbral.GetHistoryAsync(itemId, _options.Region, house, period, ct);
        return (response.Res, MapHistory(response));
    }
}