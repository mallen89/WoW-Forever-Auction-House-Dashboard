using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using WoWForeverAh.Models;

namespace WoWForeverAh.Services;

/// <summary>
/// SQLite persistence for the dashboard. Single shared connection guarded by a lock;
/// WAL mode so API readers never block the background writer.
/// All timestamps are unix seconds (UTC); daily points use the unix second of the UTC day start.
/// </summary>
public sealed class AhDatabase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly SqliteConnection _conn = new();
    private readonly object _gate = new();
    private readonly ILogger<AhDatabase> _log;

    public AhDatabase(IOptions<AhOptions> options, ILogger<AhDatabase> log, string contentRoot)
    {
        _log = log;
        var dbPath = Path.IsPathRooted(options.Value.DbPath)
            ? options.Value.DbPath
            : Path.Combine(contentRoot, options.Value.DbPath);
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        _conn.ConnectionString = $"Data Source={dbPath}";
        _conn.Open();
        Execute("PRAGMA journal_mode=WAL;");
        Execute("PRAGMA synchronous=NORMAL;");
        CreateSchema();
        _log.LogInformation("SQLite database ready at {Path}", dbPath);
    }

    // ---------------------------------------------------------------------
    // Schema
    // ---------------------------------------------------------------------

    private void CreateSchema()
    {
        Execute("""
            CREATE TABLE IF NOT EXISTS meta (
                k TEXT PRIMARY KEY,
                v TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS watchlist (
                item_id  INTEGER PRIMARY KEY,
                name     TEXT NOT NULL,
                added_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
            );
            CREATE TABLE IF NOT EXISTS current_prices (
                house       INTEGER NOT NULL,
                item_id     INTEGER NOT NULL,
                bkey        TEXT    NOT NULL DEFAULT '',
                sfx         TEXT    NOT NULL DEFAULT '',
                name        TEXT    NOT NULL,
                icon        TEXT    NOT NULL DEFAULT '',
                q           INTEGER NOT NULL DEFAULT 0,
                cls         INTEGER NOT NULL DEFAULT 0,
                sub         INTEGER NOT NULL DEFAULT 0,
                ilvl        INTEGER NOT NULL DEFAULT 0,
                req         INTEGER NOT NULL DEFAULT 0,
                minp        INTEGER,
                mkt         INTEGER,
                med         INTEGER,
                qty         INTEGER NOT NULL DEFAULT 0,
                n           INTEGER NOT NULL DEFAULT 0,
                chg24       REAL,
                inv         INTEGER NOT NULL DEFAULT 0,
                sold_per_day REAL,
                sale_rate   REAL,
                avg_sale    INTEGER,
                PRIMARY KEY (house, item_id, bkey)
            );
            CREATE INDEX IF NOT EXISTS ix_prices_house_name ON current_prices (house, name);
            CREATE TABLE IF NOT EXISTS price_points (
                house    INTEGER NOT NULL,
                item_id  INTEGER NOT NULL,
                ts       INTEGER NOT NULL,
                minp     INTEGER,
                mkt      INTEGER,
                med      INTEGER,
                qty      INTEGER,
                PRIMARY KEY (house, item_id, ts)
            );
            CREATE TABLE IF NOT EXISTS daily_points (
                house    INTEGER NOT NULL,
                item_id  INTEGER NOT NULL,
                day      INTEGER NOT NULL,
                minp     INTEGER,
                mkt      INTEGER,
                med      INTEGER,
                qty      INTEGER,
                PRIMARY KEY (house, item_id, day)
            );
            """);
    }

    // ---------------------------------------------------------------------
    // Low-level helpers (callers hold the gate)
    // ---------------------------------------------------------------------

    private SqliteCommand Cmd(string sql, params (string Name, object? Value)[] parameters)
    {
        var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private void Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        lock (_gate)
        {
            using var cmd = Cmd(sql, parameters);
            cmd.ExecuteNonQuery();
        }
    }

    private static long? LN(object? value) => value is long l ? l : null;
    private static double? DN(object? value) => value is double d ? d : null;

    // ---------------------------------------------------------------------
    // Meta
    // ---------------------------------------------------------------------

    public string? GetMeta(string key)
    {
        lock (_gate)
        {
            using var cmd = Cmd("SELECT v FROM meta WHERE k = $k", ("$k", key));
            return cmd.ExecuteScalar() as string;
        }
    }

    public void SetMeta(string key, string value)
    {
        lock (_gate) SetMetaLocked(key, value);
    }

    /// <summary>Caller must already hold the gate (used inside SaveScan's transaction).</summary>
    private void SetMetaLocked(string key, string value)
    {
        using var cmd = Cmd(
            "INSERT INTO meta (k, v) VALUES ($k, $v) ON CONFLICT(k) DO UPDATE SET v = excluded.v",
            ("$k", key), ("$v", value));
        cmd.ExecuteNonQuery();
    }

    // ---------------------------------------------------------------------
    // Houses (cached Umbral /houses response)
    // ---------------------------------------------------------------------

    public void SaveHouses(UmbralHousesResponse houses) =>
        SetMeta("houses_json", JsonSerializer.Serialize(houses, JsonOptions));

    public UmbralHousesResponse? GetHousesCached()
    {
        var json = GetMeta("houses_json");
        return json is null ? null : JsonSerializer.Deserialize<UmbralHousesResponse>(json, JsonOptions);
    }

    /// <summary>Resolved houses we poll: configured sets, non-empty, faction id &gt; 0.</summary>
    public List<HouseInfo> GetResolvedHouses(AhOptions options)
    {
        var cached = GetHousesCached();
        if (cached is null) return [];

        var resolved = new List<HouseInfo>();
        foreach (var setLetter in options.Sets.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var set = cached.Sets.FirstOrDefault(s => string.Equals(s.Set, setLetter, StringComparison.OrdinalIgnoreCase));
            if (set is null || set.Empty) continue;
            if (set.Houses.Alliance > 0) resolved.Add(new HouseInfo(set.Houses.Alliance, $"Alliance · {set.Label}", set.Set, "Alliance"));
            if (set.Houses.Horde > 0) resolved.Add(new HouseInfo(set.Houses.Horde, $"Horde · {set.Label}", set.Set, "Horde"));
            if (set.Houses.Neutral > 0) resolved.Add(new HouseInfo(set.Houses.Neutral, $"Neutral · {set.Label}", set.Set, "Neutral"));
        }
        return resolved;
    }

    // ---------------------------------------------------------------------
    // Scans
    // ---------------------------------------------------------------------

    /// <summary>
    /// Replaces the current_prices snapshot for one house and appends hourly points
    /// for watched items (best row per item: largest stack, then smallest bkey).
    /// </summary>
    public void SaveScan(int house, long ts, IReadOnlyList<ItemRow> rows)
    {
        var watched = new HashSet<int>(GetWatchlistIdsNoLock());

        lock (_gate)
        {
            using var tx = _conn.BeginTransaction();
            using (var del = Cmd("DELETE FROM current_prices WHERE house = $h", ("$h", house)))
            {
                del.Transaction = tx;
                del.ExecuteNonQuery();
            }

            using (var ins = Cmd("""
                INSERT INTO current_prices
                    (house, item_id, bkey, sfx, name, icon, q, cls, sub, ilvl, req,
                     minp, mkt, med, qty, n, chg24, inv, sold_per_day, sale_rate, avg_sale)
                VALUES
                    ($h, $id, $bkey, $sfx, $name, $icon, $q, $cls, $sub, $ilvl, $req,
                     $minp, $mkt, $med, $qty, $n, $chg24, $inv, $spd, $sr, $as)
                """,
                ("$h", house), ("$id", 0), ("$bkey", ""), ("$sfx", ""), ("$name", ""), ("$icon", ""),
                ("$q", 0), ("$cls", 0), ("$sub", 0), ("$ilvl", 0), ("$req", 0),
                ("$minp", 0L), ("$mkt", 0L), ("$med", 0L), ("$qty", 0L), ("$n", 0),
                ("$chg24", 0.0), ("$inv", 0), ("$spd", 0.0), ("$sr", 0.0), ("$as", 0L)))
            {
                ins.Transaction = tx;
                foreach (var r in rows)
                {
                    ins.Parameters["$id"].Value = r.Id;
                    ins.Parameters["$bkey"].Value = r.Bkey;
                    ins.Parameters["$sfx"].Value = r.Sfx;
                    ins.Parameters["$name"].Value = r.Name;
                    ins.Parameters["$icon"].Value = r.Icon;
                    ins.Parameters["$q"].Value = r.Q;
                    ins.Parameters["$cls"].Value = r.Cls;
                    ins.Parameters["$sub"].Value = r.Sub;
                    ins.Parameters["$ilvl"].Value = r.Ilvl;
                    ins.Parameters["$req"].Value = r.Req;
                    ins.Parameters["$minp"].Value = r.Minp;
                    ins.Parameters["$mkt"].Value = r.Mkt;
                    ins.Parameters["$med"].Value = r.Med;
                    ins.Parameters["$qty"].Value = r.Qty;
                    ins.Parameters["$n"].Value = r.N;
                    ins.Parameters["$chg24"].Value = (object?)r.Chg24 ?? DBNull.Value;
                    ins.Parameters["$inv"].Value = r.Inv;
                    ins.Parameters["$spd"].Value = (object?)r.SoldPerDay ?? DBNull.Value;
                    ins.Parameters["$sr"].Value = (object?)r.SaleRate ?? DBNull.Value;
                    ins.Parameters["$as"].Value = r.AvgSale;
                    ins.ExecuteNonQuery();
                }
            }

            // Hourly points for watched items, straight from this scan.
            foreach (var (_, best) in BestRowsPerItem(rows).Where(kv => watched.Contains(kv.Key)))
                UpsertHourlyLocked(house, best.Id, ts, best.Minp, best.Mkt, best.Med, best.Qty, tx);

            SetMetaLocked($"last_scan_{house}", ts.ToString());
            SetMetaLocked($"last_scan_count_{house}", rows.Count.ToString());
            // Wall-clock time of this poll: lets the UI tell "snapshot unchanged
            // but we did poll again" from "nothing happened yet".
            SetMetaLocked($"poll_epoch_{house}",
                DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());
            tx.Commit();
        }

        _log.LogDebug("Saved scan for house {House}: {Count} rows at {Ts}", house, rows.Count, ts);
    }

    private static IEnumerable<KeyValuePair<int, ItemRow>> BestRowsPerItem(IReadOnlyList<ItemRow> rows)
    {
        var best = new Dictionary<int, ItemRow>();
        foreach (var r in rows)
        {
            if (!best.TryGetValue(r.Id, out var cur)
                || r.Qty > cur.Qty
                || (r.Qty == cur.Qty && string.CompareOrdinal(r.Bkey, cur.Bkey) < 0))
                best[r.Id] = r;
        }
        return best;
    }

    public List<ScanInfo> GetScans()
    {
        lock (_gate)
        {
            using var cmd = Cmd("SELECT k, v FROM meta WHERE k LIKE 'last_scan\\_%' ESCAPE '\\'");
            using var reader = cmd.ExecuteReader();
            var scans = new List<ScanInfo>();
            while (reader.Read())
            {
                var key = reader.GetString(0); // last_scan_{house}
                var housePart = key["last_scan_".Length..];
                if (!int.TryParse(housePart, out var house)) continue;
                var ts = long.TryParse(reader.GetString(1), out var t) ? t : 0;
                var countKey = $"last_scan_count_{house}";
                using var countCmd = Cmd("SELECT v FROM meta WHERE k = $k", ("$k", countKey));
                var countRaw = countCmd.ExecuteScalar() as string;
                var count = int.TryParse(countRaw, out var c) ? c : 0;
                var epochKey = $"poll_epoch_{house}";
                using var epochCmd = Cmd("SELECT v FROM meta WHERE k = $k", ("$k", epochKey));
                var epochRaw = epochCmd.ExecuteScalar() as string;
                var polledAt = long.TryParse(epochRaw, out var p) ? p : 0;
                scans.Add(new ScanInfo(house, ts, count, polledAt));
            }
            return scans.OrderBy(s => s.House).ToList();
        }
    }

    // ---------------------------------------------------------------------
    // Watchlist
    // ---------------------------------------------------------------------

    public List<(int Id, string Name)> GetWatchlist()
    {
        lock (_gate)
        {
            using var cmd = Cmd("SELECT item_id, name FROM watchlist ORDER BY added_at");
            using var reader = cmd.ExecuteReader();
            var list = new List<(int, string)>();
            while (reader.Read()) list.Add((reader.GetInt32(0), reader.GetString(1)));
            return list;
        }
    }

    public List<int> GetWatchlistIds()
    {
        lock (_gate)
        {
            using var cmd = Cmd("SELECT item_id FROM watchlist");
            using var reader = cmd.ExecuteReader();
            var list = new List<int>();
            while (reader.Read()) list.Add(reader.GetInt32(0));
            return list;
        }
    }

    private List<int> GetWatchlistIdsNoLock()
    {
        using var cmd = Cmd("SELECT item_id FROM watchlist");
        using var reader = cmd.ExecuteReader();
        var list = new List<int>();
        while (reader.Read()) list.Add(reader.GetInt32(0));
        return list;
    }

    public void AddWatchlist(int itemId, string name) => Execute(
        "INSERT INTO watchlist (item_id, name) VALUES ($id, $name) ON CONFLICT(item_id) DO UPDATE SET name = excluded.name",
        ("$id", itemId), ("$name", name));

    public bool RemoveWatchlist(int itemId)
    {
        lock (_gate)
        {
            using var cmd = Cmd("DELETE FROM watchlist WHERE item_id = $id", ("$id", itemId));
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public bool IsWatched(int itemId)
    {
        lock (_gate)
        {
            using var cmd = Cmd("SELECT 1 FROM watchlist WHERE item_id = $id", ("$id", itemId));
            return cmd.ExecuteScalar() is not null;
        }
    }

    /// <summary>Watchlist joined with the best current_prices row for the house.</summary>
    public List<PriceRow> GetWatchlistWithPrices(int house, string itemUrlPattern)
    {
        lock (_gate)
        {
            using var cmd = Cmd("""
                SELECT w.item_id,
                       COALESCE(p.name, w.name)  AS name,
                       COALESCE(p.icon, '')      AS icon,
                       COALESCE(p.q, 0)          AS q,
                       COALESCE(p.cls, 0)        AS cls,
                       COALESCE(p.sub, 0)        AS sub,
                       COALESCE(p.ilvl, 0)       AS ilvl,
                       p.minp, p.mkt, p.med, p.qty, p.n, p.chg24,
                       p.sold_per_day, p.sale_rate, p.avg_sale
                FROM watchlist w
                LEFT JOIN (
                    SELECT * FROM (
                        SELECT cp.*, ROW_NUMBER() OVER (
                            PARTITION BY cp.item_id ORDER BY cp.qty DESC, cp.bkey ASC
                        ) AS rn
                        FROM current_prices cp WHERE cp.house = $h
                    ) WHERE rn = 1
                ) p ON p.item_id = w.item_id
                ORDER BY w.added_at
                """, ("$h", house));

            using var reader = cmd.ExecuteReader();
            var list = new List<PriceRow>();
            while (reader.Read())
            {
                var id = reader.GetInt32(0);
                list.Add(new PriceRow(
                    Id: id,
                    Name: reader.GetString(1),
                    Icon: reader.GetString(2),
                    Q: reader.GetInt32(3),
                    Cls: reader.GetInt32(4),
                    Sub: reader.GetInt32(5),
                    Ilvl: reader.GetInt32(6),
                    Minp: LN(reader.IsDBNull(7) ? null : reader.GetValue(7)),
                    Mkt: LN(reader.IsDBNull(8) ? null : reader.GetValue(8)),
                    Med: LN(reader.IsDBNull(9) ? null : reader.GetValue(9)),
                    Qty: LN(reader.IsDBNull(10) ? null : reader.GetValue(10)),
                    N: reader.IsDBNull(11) ? null : reader.GetInt32(11),
                    Chg24: DN(reader.IsDBNull(12) ? null : reader.GetValue(12)),
                    SoldPerDay: DN(reader.IsDBNull(13) ? null : reader.GetValue(13)),
                    SaleRate: DN(reader.IsDBNull(14) ? null : reader.GetValue(14)),
                    AvgSale: LN(reader.IsDBNull(15) ? null : reader.GetValue(15)),
                    Watched: true,
                    Url: string.Format(itemUrlPattern, id)));
            }
            return list;
        }
    }

    /// <summary>All rows for one house (market browser). ~30k rows.</summary>
    public List<PriceRow> GetMarketRows(int house, string itemUrlPattern)
    {
        lock (_gate)
        {
            using var cmd = Cmd("""
                SELECT cp.item_id, cp.name, cp.icon, cp.q, cp.cls, cp.sub, cp.ilvl,
                       cp.minp, cp.mkt, cp.med, cp.qty, cp.n, cp.chg24,
                       cp.sold_per_day, cp.sale_rate, cp.avg_sale,
                       CASE WHEN w.item_id IS NULL THEN 0 ELSE 1 END AS watched
                FROM current_prices cp
                LEFT JOIN watchlist w ON w.item_id = cp.item_id
                WHERE cp.house = $h
                ORDER BY cp.name COLLATE NOCASE, cp.bkey
                """, ("$h", house));

            using var reader = cmd.ExecuteReader();
            var list = new List<PriceRow>(8192);
            while (reader.Read())
            {
                var id = reader.GetInt32(0);
                list.Add(new PriceRow(
                    Id: id,
                    Name: reader.GetString(1),
                    Icon: reader.GetString(2),
                    Q: reader.GetInt32(3),
                    Cls: reader.GetInt32(4),
                    Sub: reader.GetInt32(5),
                    Ilvl: reader.GetInt32(6),
                    Minp: LN(reader.IsDBNull(7) ? null : reader.GetValue(7)),
                    Mkt: LN(reader.IsDBNull(8) ? null : reader.GetValue(8)),
                    Med: LN(reader.IsDBNull(9) ? null : reader.GetValue(9)),
                    Qty: LN(reader.IsDBNull(10) ? null : reader.GetValue(10)),
                    N: reader.IsDBNull(11) ? null : reader.GetInt32(11),
                    Chg24: DN(reader.IsDBNull(12) ? null : reader.GetValue(12)),
                    SoldPerDay: DN(reader.IsDBNull(13) ? null : reader.GetValue(13)),
                    SaleRate: DN(reader.IsDBNull(14) ? null : reader.GetValue(14)),
                    AvgSale: LN(reader.IsDBNull(15) ? null : reader.GetValue(15)),
                    Watched: reader.GetInt32(16) == 1,
                    Url: string.Format(itemUrlPattern, id)));
            }
            return list;
        }
    }

    /// <summary>Name/icon/quality/class for an item, preferring its best price row, then the watchlist.</summary>
    public (string Name, string Icon, int Q, int Cls)? GetItemMeta(int itemId, int house)
    {
        lock (_gate)
        {
            using var cmd = Cmd("""
                SELECT name, icon, q, cls FROM (
                    SELECT name, icon, q, cls, ROW_NUMBER() OVER (ORDER BY qty DESC, bkey ASC) AS rn
                    FROM current_prices WHERE house = $h AND item_id = $id
                ) WHERE rn = 1
                """, ("$h", house), ("$id", itemId));
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
                return (reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3));

            using var wlCmd = Cmd("SELECT name FROM watchlist WHERE item_id = $id", ("$id", itemId));
            var name = wlCmd.ExecuteScalar() as string;
            return name is null ? null : (name, "", 0, 0);
        }
    }

    /// <summary>Top consumables (cls = 0) by sold_per_day for seeding the starter watchlist.</summary>
    public List<(int Id, string Name)> TopConsumables(int house, int limit)
    {
        lock (_gate)
        {
            using var cmd = Cmd("""
                SELECT item_id, name FROM (
                    SELECT item_id, name, sold_per_day,
                           ROW_NUMBER() OVER (PARTITION BY item_id ORDER BY qty DESC, bkey ASC) AS rn
                    FROM current_prices WHERE house = $h AND cls = 0 AND sold_per_day IS NOT NULL
                ) WHERE rn = 1
                ORDER BY sold_per_day DESC
                LIMIT $lim
                """, ("$h", house), ("$lim", limit));
            using var reader = cmd.ExecuteReader();
            var list = new List<(int, string)>();
            while (reader.Read()) list.Add((reader.GetInt32(0), reader.GetString(1)));
            return list;
        }
    }

    // ---------------------------------------------------------------------
    // History points
    // ---------------------------------------------------------------------

    private void UpsertHourlyLocked(int house, int itemId, long ts, long minp, long mkt, long med, long qty, SqliteTransaction tx)
    {
        using var cmd = Cmd("""
            INSERT INTO price_points (house, item_id, ts, minp, mkt, med, qty)
            VALUES ($h, $id, $ts, $minp, $mkt, $med, $qty)
            ON CONFLICT(house, item_id, ts) DO UPDATE SET
                minp = excluded.minp, mkt = excluded.mkt, med = excluded.med, qty = excluded.qty
            """, ("$h", house), ("$id", itemId), ("$ts", ts), ("$minp", minp), ("$mkt", mkt), ("$med", med), ("$qty", qty));
        cmd.Transaction = tx;
        cmd.ExecuteNonQuery();
    }

    private void UpsertDailyLocked(int house, int itemId, long day, long minp, long mkt, long med, long qty, SqliteTransaction tx)
    {
        using var cmd = Cmd("""
            INSERT INTO daily_points (house, item_id, day, minp, mkt, med, qty)
            VALUES ($h, $id, $day, $minp, $mkt, $med, $qty)
            ON CONFLICT(house, item_id, day) DO UPDATE SET
                minp = excluded.minp, mkt = excluded.mkt, med = excluded.med, qty = excluded.qty
            """, ("$h", house), ("$id", itemId), ("$day", day), ("$minp", minp), ("$mkt", mkt), ("$med", med), ("$qty", qty));
        cmd.Transaction = tx;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Bulk upsert of hourly points (backfill). One transaction.</summary>
    public void UpsertHourlyMany(int house, int itemId, IReadOnlyList<HistoryPoint> points)
    {
        if (points.Count == 0) return;
        lock (_gate)
        {
            using var tx = _conn.BeginTransaction();
            foreach (var p in points)
                UpsertHourlyLocked(house, itemId, p.Ts, p.Minp, p.Mkt, p.Med, p.Qty, tx);
            tx.Commit();
        }
    }

    /// <summary>Bulk upsert of daily points (backfill). One transaction.</summary>
    public void UpsertDailyMany(int house, int itemId, IReadOnlyList<HistoryPoint> points)
    {
        if (points.Count == 0) return;
        lock (_gate)
        {
            using var tx = _conn.BeginTransaction();
            foreach (var p in points)
                UpsertDailyLocked(house, itemId, p.Ts, p.Minp, p.Mkt, p.Med, p.Qty, tx);
            tx.Commit();
        }
    }

    public List<HistoryPoint> GetHourly(int house, int itemId, long fromTs)
    {
        lock (_gate)
        {
            using var cmd = Cmd("""
                SELECT ts, COALESCE(minp,0), COALESCE(mkt,0), COALESCE(med,0), COALESCE(qty,0)
                FROM price_points
                WHERE house = $h AND item_id = $id AND ts >= $from
                ORDER BY ts
                """, ("$h", house), ("$id", itemId), ("$from", fromTs));
            using var reader = cmd.ExecuteReader();
            var list = new List<HistoryPoint>();
            while (reader.Read())
                list.Add(new HistoryPoint(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4)));
            return list;
        }
    }

    public List<HistoryPoint> GetDaily(int house, int itemId, long fromDay)
    {
        lock (_gate)
        {
            using var cmd = Cmd("""
                SELECT day, COALESCE(minp,0), COALESCE(mkt,0), COALESCE(med,0), COALESCE(qty,0)
                FROM daily_points
                WHERE house = $h AND item_id = $id AND day >= $from
                ORDER BY day
                """, ("$h", house), ("$id", itemId), ("$from", fromDay));
            using var reader = cmd.ExecuteReader();
            var list = new List<HistoryPoint>();
            while (reader.Read())
                list.Add(new HistoryPoint(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4)));
            return list;
        }
    }

    public long? MaxHourlyTs(int house, int itemId)
    {
        lock (_gate)
        {
            using var cmd = Cmd("SELECT MAX(ts) FROM price_points WHERE house = $h AND item_id = $id", ("$h", house), ("$id", itemId));
            var value = cmd.ExecuteScalar();
            return value is long l ? l : null;
        }
    }

    public long? MaxDailyDay(int house, int itemId)
    {
        lock (_gate)
        {
            using var cmd = Cmd("SELECT MAX(day) FROM daily_points WHERE house = $h AND item_id = $id", ("$h", house), ("$id", itemId));
            var value = cmd.ExecuteScalar();
            return value is long l ? l : null;
        }
    }

}