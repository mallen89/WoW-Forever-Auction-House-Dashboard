# WoW Forever Auction House Dashboard

A private price dashboard for **World of Warcraft: Forever** auction houses.
It polls the [Umbral Market](https://umbralmarket.com/forever) API hourly, stores
snapshots in SQLite, and shows watchlist prices, price history charts and a
full market browser styled with the Corona Free admin theme.

## Stack

- **Backend**: ASP.NET Core minimal API (net10.0), single NuGet dependency
  (`Microsoft.Data.Sqlite`).
- **Frontend**: static files in `wwwroot` — vanilla JS, jQuery + Chart.js 2.x
  bundled with the [Corona Free](https://www.bootstrapdash.com/product/corona-free)
  Bootstrap 5 dark theme (vendored, MIT). No build step.
- **Database**: SQLite in WAL mode at `data/ah.sqlite` (gitignored).

## Run

```powershell
dotnet run
```

Then open <http://localhost:5156> (or whatever port Kestrel picks).

To view it from other devices on the local network, bind to all interfaces:

```powershell
dotnet run --launch-profile network
```

and open `http://<your-lan-ip>:5156` (e.g. `http://192.168.2.10:5156`).
Windows Firewall needs an inbound TCP rule for the port:

```powershell
# elevated
New-NetFirewallRule -DisplayName "WoW-Forever-AH-5156" -Direction Inbound `
  -Protocol TCP -LocalPort 5156 -Action Allow
```

On first run the app:

1. resolves the configured houses from Umbral `/houses?region=us` (PvE set B:
   Alliance 111, Horde 114, Neutral 117),
2. polls a full item scan (~32k rows per house),
3. seeds a starter watchlist with the top 8 consumables by sales per day
   (removable in the UI),
4. backfills 7 days of hourly and all available daily history for watched items.

## Configuration (`appsettings.json`)

| Key | Meaning |
| --- | --- |
| `Umbral:BaseUrl` | API base URL (default `https://umbralmarket.com/api/forever/v1`) |
| `Ah:Region` | `us` |
| `Umbral:UserAgent` | Sent on every request |
| `Ah:Sets` | Umbral house sets to poll (default `["B"]` = PvE) |
| `Ah:DefaultHouse` | House used when none is selected in the UI (default 114, Horde PvE) |
| `Ah:DbPath` | SQLite file location |
| `Ah:PollMinutes` | Poll interval; Blizzard publishes hourly snapshots |
| `Ah:RaidWindow:StartHour` / `EndHour` | Local-hours window shaded on charts (default 18–23) |

## Pages

- **Dashboard (`index.html`)** — stat cards, watchlist table (min / market /
  median / stack / listings / 24 h change / sold per day), item search to add
  or remove items, and a price history chart (24 h / 7 d / 30 d / all) with
  raid-window shading and an in-window vs out-of-window premium summary.
- **Market browser (`market.html`)** — every item in the selected house with
  name/class/quality/watched filters, sortable columns, pagination and
  watch-star toggles.

The house selector in the navbar switches between Alliance, Horde and Neutral
PvE houses; the choice is persisted in `localStorage`.

## API (backend)

| Endpoint | Description |
| --- | --- |
| `GET /api/bootstrap` | Config, houses, scan metadata, watchlist with prices |
| `GET /api/status` | Scan timestamps, watch count, raid window |
| `GET /api/houses` | Resolved houses to poll |
| `GET /api/market?house=` | Full-house price rows |
| `GET /api/watchlist?house=` | Watchlist with prices |
| `POST /api/watchlist` | Add item (`{"id": 123}`) |
| `DELETE /api/watchlist/{id}` | Remove item |
| `GET /api/history/{id}?house=&period=` | Hourly (24h/7d) or daily (30d/all) history |
| `GET /api/search?q=` | Umbral item search |
| `POST /api/refresh` | Trigger an immediate poll |

## Data source & attribution

All prices come from the **Umbral Market API** — hourly Blizzard auction house
scans with 7 days of hourly and ~90 days of daily history. Prices are copper
per unit; times are unix seconds. Item names link to
`https://umbralmarket.com/forever/item/{id}` and every page links back to
[umbralmarket.com/forever](https://umbralmarket.com/forever).

Item class ids (0 = Consumable, 1 = Bag, 2 = Weapon, 4 = Armor, 5 = Jewelry,
6 = Ammo, 7 = Trade Goods, 9 = Recipe, 11 = Quiver, 12 = Quest, 13 = Key,
15 = Misc) are **empirical** — derived from live `/items` data, since the Umbral
docs have no official class legend. Unknown ids render as "Unknown (ID)".

One API quirk, also verified empirically: `/items` **ignores** the `house=`
parameter (every house echoes the Alliance default) and must be selected with
`set=` + `faction=` instead; `/history` does honour `house=`.

## Theme

Corona Free by [BootstrapDash](https://www.bootstrapdash.com/product/corona-free)
(MIT), vendored into `wwwroot/assets` including its license file.