using System.Text.Json;
using System.Text.Json.Serialization;

namespace WoWForeverAh.Models;

// ---------------------------------------------------------------------------
// Umbral Market API response models (https://umbralmarket.com/forever/developers)
// Prices are copper per unit, times are unix seconds.
// ---------------------------------------------------------------------------

public sealed class UmbralItemsResponse
{
    public long Ts { get; set; }
    public string[] Fields { get; set; } = Array.Empty<string>();
    public JsonElement[][] Rows { get; set; } = Array.Empty<JsonElement[]>();
}

/// <summary>One row of /items, mapped by field name (order-independent).</summary>
public sealed record ItemRow(
    int Id, string Bkey, string Sfx, string Name, int Q, string Icon,
    int Cls, int Sub, int Ilvl, int Req,
    long Minp, long Mkt, long Med, long Qty, int N,
    double? Chg24, int Inv, double? SoldPerDay, double? SaleRate, long AvgSale)
{
    public static ItemRow From(JsonElement[] row, IReadOnlyDictionary<string, int> idx) => new(
        Id: I32(row, idx, "id"),
        Bkey: Str(row, idx, "bkey"),
        Sfx: Str(row, idx, "sfx"),
        Name: Str(row, idx, "name"),
        Q: I32(row, idx, "q"),
        Icon: Str(row, idx, "icon"),
        Cls: I32(row, idx, "cls"),
        Sub: I32(row, idx, "sub"),
        Ilvl: I32(row, idx, "ilvl"),
        Req: I32(row, idx, "req"),
        Minp: I64(row, idx, "minp"),
        Mkt: I64(row, idx, "mkt"),
        Med: I64(row, idx, "med"),
        Qty: I64(row, idx, "qty"),
        N: I32(row, idx, "n"),
        Chg24: Dbl(row, idx, "chg24"),
        Inv: I32(row, idx, "inv"),
        SoldPerDay: Dbl(row, idx, "sold_per_day"),
        SaleRate: Dbl(row, idx, "sale_rate"),
        AvgSale: I64(row, idx, "avg_sale"));

    private static int Idx(IReadOnlyDictionary<string, int> idx, string key) =>
        idx.TryGetValue(key, out var i) ? i : -1;

    private static string Str(JsonElement[] row, IReadOnlyDictionary<string, int> idx, string key)
    {
        var i = Idx(idx, key);
        return i >= 0 && row[i].ValueKind == JsonValueKind.String ? row[i].GetString() ?? "" : "";
    }

    private static int I32(JsonElement[] row, IReadOnlyDictionary<string, int> idx, string key)
    {
        var i = Idx(idx, key);
        return i >= 0 && row[i].ValueKind == JsonValueKind.Number ? row[i].GetInt32() : 0;
    }

    private static long I64(JsonElement[] row, IReadOnlyDictionary<string, int> idx, string key)
    {
        var i = Idx(idx, key);
        return i >= 0 && row[i].ValueKind == JsonValueKind.Number ? row[i].GetInt64() : 0;
    }

    private static double? Dbl(JsonElement[] row, IReadOnlyDictionary<string, int> idx, string key)
    {
        var i = Idx(idx, key);
        return i >= 0 && row[i].ValueKind == JsonValueKind.Number ? row[i].GetDouble() : null;
    }
}

public sealed class UmbralHousesResponse
{
    public string Region { get; set; } = "";
    public string DefaultSet { get; set; } = "";
    public UmbralHouseSet[] Sets { get; set; } = Array.Empty<UmbralHouseSet>();
}

public sealed class UmbralHouseSet
{
    public string Set { get; set; } = "";
    public string? Ruleset { get; set; }
    public string Label { get; set; } = "";
    public bool Empty { get; set; }
    public UmbralHouseIds Houses { get; set; } = new();
}

public sealed class UmbralHouseIds
{
    public int Alliance { get; set; }
    public int Horde { get; set; }
    public int Neutral { get; set; }
}

/// <summary>GET /item/{id} — one item in every house of a region.</summary>
public sealed class UmbralItemResponse
{
    public UmbralItemInfo Item { get; set; } = new();
}

public sealed class UmbralItemInfo
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Q { get; set; }
    public string Icon { get; set; } = "";
    public int Cls { get; set; }
    public int Sub { get; set; }
    public int Ilvl { get; set; }
    public int Req { get; set; }
    public int Inv { get; set; }
}

public sealed class UmbralHistoryResponse
{
    public string Res { get; set; } = "";
    public string[] Fields { get; set; } = Array.Empty<string>();
    public JsonElement[][] Points { get; set; } = Array.Empty<JsonElement[]>();
}

public sealed class UmbralSearchResponse
{
    public SearchResultItem[] Items { get; set; } = Array.Empty<SearchResultItem>();
}

public sealed class SearchResultItem
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Q { get; set; }
    public string Url { get; set; } = "";
}

// ---------------------------------------------------------------------------
// API output models consumed by the frontend.
// ---------------------------------------------------------------------------

/// <summary>One auction-house price row (watchlist or market browser).
/// Prices/counts are null when the item has no listing in the selected house.</summary>
public sealed record PriceRow(
    int Id, string Name, string Icon, int Q, int Cls, int Sub, int Ilvl,
    long? Minp, long? Mkt, long? Med, long? Qty, int? N,
    double? Chg24, double? SoldPerDay, double? SaleRate, long? AvgSale,
    bool Watched, string Url);

public sealed record HistoryPoint(long Ts, long Minp, long Mkt, long Med, long Qty);

public sealed record HistoryResponse(
    int Id, string Name, string Icon, int Q, int House, string Res, HistoryPoint[] Points);

public sealed record HouseInfo(int Id, string Name, string Set, string Faction);

public sealed record RaidWindowConfig(int StartHour, int EndHour);

public sealed record StatusResponse(ScanInfo[] Scans, int WatchCount, RaidWindowConfig RaidWindow, int DefaultHouse, string Region);

public sealed record ScanInfo(int House, long Ts, int Items, long PolledAt);

public sealed record BootstrapResponse(AppConfig Config, HouseInfo[] Houses, ScanInfo[] Scans, List<PriceRow> Watchlist);

public sealed record AppConfig(
    string Region, int DefaultHouse, int PollMinutes, RaidWindowConfig RaidWindow, string ItemUrlPattern);

public sealed record ErrorResponse(string Error);

public sealed record AddWatchRequest(int Id);

public sealed record WatchlistResponse(bool Ok, PriceRow? Item, List<PriceRow> Watchlist);

public sealed record MarketResponse(int House, long Ts, int Count, List<PriceRow> Items);

public sealed record RefreshResponse(bool Ok, string Message);

public sealed record SearchResponseItem(int Id, string Name, int Q, string Url);