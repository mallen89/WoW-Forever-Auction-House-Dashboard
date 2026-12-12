using System.IO.Compression;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Options;
using WoWForeverAh.Models;
using WoWForeverAh.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<UmbralOptions>(builder.Configuration.GetSection("Umbral"));
builder.Services.Configure<AhOptions>(builder.Configuration.GetSection("Ah"));

builder.Services.AddHttpClient<UmbralClient>((sp, client) =>
{
    var options = sp.GetRequiredService<IOptions<UmbralOptions>>().Value;
    client.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(60);
    client.DefaultRequestHeaders.UserAgent.ParseAdd(options.UserAgent);
    // No manual Accept-Encoding: HttpClient adds "gzip, deflate" itself and transparently decodes.
});

builder.Services.AddSingleton(sp => new AhDatabase(
    sp.GetRequiredService<IOptions<AhOptions>>(),
    sp.GetRequiredService<ILogger<AhDatabase>>(),
    sp.GetRequiredService<IHostEnvironment>().ContentRootPath));

builder.Services.AddSingleton<FetcherService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<FetcherService>());

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
});
builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);

var app = builder.Build();
var log = app.Logger;

var ahOptions = app.Services.GetRequiredService<IOptions<AhOptions>>().Value;
const string ItemUrlPattern = "https://umbralmarket.com/forever/item/{0}";

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

AppConfig BuildConfig() => new(
    Region: ahOptions.Region,
    DefaultHouse: app.Services.GetRequiredService<FetcherService>().ResolveDefaultHouse(),
    PollMinutes: ahOptions.PollMinutes,
    RaidWindow: new RaidWindowConfig(ahOptions.RaidWindow.StartHour, ahOptions.RaidWindow.EndHour),
    ItemUrlPattern: ItemUrlPattern);

int ResolveHouse(string? houseParam)
{
    if (int.TryParse(houseParam, out var house) && house > 0) return house;
    return app.Services.GetRequiredService<FetcherService>().ResolveDefaultHouse();
}

List<HouseInfo> GetHouses() => app.Services.GetRequiredService<FetcherService>().HousesToPoll();

// ---------------------------------------------------------------------------
// API
// ---------------------------------------------------------------------------

app.MapGet("/api/bootstrap", (AhDatabase db) =>
{
    var fetcher = app.Services.GetRequiredService<FetcherService>();
    var house = fetcher.ResolveDefaultHouse();
    var bootstrap = new BootstrapResponse(
        Config: BuildConfig(),
        Houses: GetHouses().ToArray(),
        Scans: db.GetScans().ToArray(),
        Watchlist: db.GetWatchlistWithPrices(house, ItemUrlPattern));
    return Results.Ok(bootstrap);
});

app.MapGet("/api/status", (AhDatabase db, FetcherService fetcher) =>
{
    var status = new StatusResponse(
        Scans: db.GetScans().ToArray(),
        WatchCount: db.GetWatchlistIds().Count,
        RaidWindow: new RaidWindowConfig(ahOptions.RaidWindow.StartHour, ahOptions.RaidWindow.EndHour),
        DefaultHouse: fetcher.ResolveDefaultHouse(),
        Region: ahOptions.Region);
    return Results.Ok(status);
});

app.MapGet("/api/houses", () => Results.Ok(GetHouses()));

app.MapGet("/api/market", (string? house, AhDatabase db) =>
{
    var h = ResolveHouse(house);
    var rows = db.GetMarketRows(h, ItemUrlPattern);
    var ts = long.TryParse(db.GetMeta($"last_scan_{h}"), out var t) ? t : 0;
    return Results.Ok(new MarketResponse(h, ts, rows.Count, rows));
});

app.MapGet("/api/watchlist", (string? house, AhDatabase db) =>
    Results.Ok(db.GetWatchlistWithPrices(ResolveHouse(house), ItemUrlPattern)));

app.MapPost("/api/watchlist", async (AddWatchRequest request, string? house, AhDatabase db,
    UmbralClient umbral, FetcherService fetcher, HttpContext http) =>
{
    if (request.Id <= 0)
        return Results.BadRequest(new ErrorResponse("id must be a positive item id"));

    var h = ResolveHouse(house);
    if (db.IsWatched(request.Id))
        return Results.Ok(new WatchlistResponse(true, null, db.GetWatchlistWithPrices(h, ItemUrlPattern)));

    // Resolve a display name: Umbral item info first, then local metadata, then a neutral fallback.
    var name = "";
    try
    {
        var info = await umbral.GetItemAsync(request.Id, ahOptions.Region, http.RequestAborted);
        name = info.Item.Name;
    }
    catch (Exception ex)
    {
        log.LogWarning(ex, "Could not resolve name for item {Id}; using fallback", request.Id);
    }
    if (string.IsNullOrWhiteSpace(name))
    {
        var meta = db.GetItemMeta(request.Id, h);
        if (meta is { } m) name = m.Name;
    }
    if (string.IsNullOrWhiteSpace(name)) name = $"Item {request.Id}";

    db.AddWatchlist(request.Id, name);
    fetcher.TriggerRefresh(); // pull fresh prices + start history for the new item
    return Results.Ok(new WatchlistResponse(true, null, db.GetWatchlistWithPrices(h, ItemUrlPattern)));
});

app.MapDelete("/api/watchlist/{id:int}", (int id, string? house, AhDatabase db) =>
{
    db.RemoveWatchlist(id);
    return Results.Ok(new WatchlistResponse(true, null, db.GetWatchlistWithPrices(ResolveHouse(house), ItemUrlPattern)));
});

app.MapGet("/api/history/{id:int}", async (int id, string? house, string? period, AhDatabase db,
    FetcherService fetcher, HttpContext http) =>
{
    period = string.IsNullOrWhiteSpace(period) ? "24h" : period.ToLowerInvariant();
    if (period is not ("24h" or "7d" or "30d" or "all"))
        return Results.BadRequest(new ErrorResponse("period must be one of 24h, 7d, 30d, all"));

    var h = ResolveHouse(house);
    var hourly = period is "24h" or "7d";
    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var from = hourly
        ? now - (period == "24h" ? 86400L : 7L * 86400)
        : (period == "30d" ? now - 30L * 86400 : 0L);

    var points = hourly ? db.GetHourly(h, id, from) : db.GetDaily(h, id, from);
    var res = hourly ? "1h" : "1d";

    // If the DB is empty or stale, fetch from Umbral and merge.
    var stale = points.Count == 0 ||
        (hourly ? points[^1].Ts < now - 3 * 3600 : points[^1].Ts < now - 2 * 86400);
    if (stale)
    {
        try
        {
            var (apiRes, apiPoints) = await fetcher.FetchHistoryAsync(id, h, period, http.RequestAborted);
            res = apiRes;
            if (apiRes == "1h") db.UpsertHourlyMany(h, id, apiPoints);
            else db.UpsertDailyMany(h, id, apiPoints);
            points = apiRes == "1h" ? db.GetHourly(h, id, from) : db.GetDaily(h, id, from);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            log.LogWarning(ex, "Live history fetch failed for item {Id} house {House}; serving stored data", id, h);
        }
    }

    var meta = db.GetItemMeta(id, h);
    var name = meta?.Name ?? $"Item {id}";
    var icon = meta?.Icon ?? "";
    var q = meta?.Q ?? 0;

    return Results.Ok(new HistoryResponse(id, name, icon, q, h, res, points.ToArray()));
});

app.MapGet("/api/search", async (string? q, UmbralClient umbral, HttpContext http) =>
{
    if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 2)
        return Results.Ok(Array.Empty<SearchResponseItem>());

    var response = await umbral.SearchAsync(q.Trim(), http.RequestAborted);
    return Results.Ok(response.Items
        .Select(i => new SearchResponseItem(i.Id, i.Name, i.Q, i.Url))
        .ToArray());
});

app.MapPost("/api/refresh", (FetcherService fetcher) =>
{
    fetcher.TriggerRefresh();
    return Results.Ok(new RefreshResponse(true, "Refresh scheduled"));
});

// ---------------------------------------------------------------------------
// Static frontend
// ---------------------------------------------------------------------------

app.UseResponseCompression();
app.UseDefaultFiles();
app.UseStaticFiles();

app.Run();