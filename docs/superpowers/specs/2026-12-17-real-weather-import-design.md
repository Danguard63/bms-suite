# Real weather import for the TE weather editor: design

Date: 2026-12-17. Status: draft for approval (builder check done).

## Intent

The Campaign Editor's TE weather editor (Theater files > TE weather (.fmap)...) lets the user paint a TE's weather map by
hand. This feature fills that map with the real weather of a chosen moment, taken from NOAA's free GFS model, so a TE
can fly in the weather of a real day: today, the next few days, or a past date. The user can still retouch the map by
hand and saves it the usual way.

Why: realism and immersion in TEs with little effort, for any theater (GFS is global). The idea came from the US
Southwest add-on, which does real weather for its own theater only; ours works on every theater the Suite knows.

## Goals

- One action in the weather window: pick a date and hour (UTC), get the whole map filled with real weather.
- Works for every theater whose geographic position the Suite knows (Theater.txt), stock and add-on.
- Past dates from the GFS archive (from 22 March 2021 12z, the first GFS v16 run; found in the final review: older runs have no `atmos/` folder and no low/middle cloud fields) and forecasts up to 5 days ahead.
- No account, no key; the only service contacted is NOAA's public GFS archive on AWS.
- The import is one undo step; nothing is written to disk until the user presses Save weather.

## Non-goals (for now)

- Weather that changes hour by hour during a flight (BMS's per-theater `Campaign\WeatherMapsUpdates` folder). That
  folder is shared by every TE and campaign of a theater; it is a later step built on the same import.
- Campaign weather (.cmp); only TE weather maps.
- New brushes per field (pressure, wind...).

## Anti-goals (would make it a failure even if it runs)

- Writing anything outside the TE being edited (no theater-wide files, nothing in BMS's shared folders).
- Values in the wrong units or the wrong place (a map that looks plausible but is mirrored, shifted or in km/h where
  BMS wants knots). Every unit and field meaning used must be checked, see "Fields".
- Big downloads: one import should stay around 25 MB or less, and repeated imports of the same time must come from a
  local cache.
- Freezing the window while downloading.

## Constraints

- Grid orientation of .fmap is known and confirmed in flight: row 0 = north, column 0 = west, cells edge to edge over
  the theater square (`WeatherMap.CellCenterKm`).
- Cell position to latitude/longitude: the theater's transverse Mercator from `NewTerrain\Theater.txt`
  (`CampaignWorkspace.TheaterKnown`, `TheaterConfig.ToLatLon`). When `TheaterKnown` is false the import is disabled
  with the reason shown ("this theater's position on Earth is not known").
- Both map versions the editor handles (v5 28 fields, v8 30 fields) are written correctly.
- Time is UTC throughout, matching the .cmp/TE clock (Zulu).

## Approaches considered

1. **Fixed map for one TE (chosen by the user).** Import one moment into the TE's .fmap in the editor; retouch and save.
   Touches one TE, reuses the editor, save path and backups already tested in flight.
2. **Hourly sequence in WeatherMapsUpdates.** More realistic (weather evolves), but theater-wide and needs the exact
   rule BMS uses to pick the file each hour. Deferred; it reuses approach 1's import.

How the data is read (builder-level choice made here, can be revisited):

- **A. Own GRIB2 reader in Core (chosen).** GFS 0.25° files use grid template 3.0 (regular lat/lon) and data template
  5.3 (complex packing with spatial differencing), checked on a real file. A reader for exactly these two templates
  is a few hundred lines, keeps the Campaign Editor free of GDAL, and is fully testable.
- B. GDAL (already shipped with Terrain Tool) through TerrainTool.Gis. Less code, but adds the large GDAL runtime to
  the Campaign Editor. Kept as the cross-check in tests only if convenient.
- C. NOMADS "grib filter" (server cuts the region). Smaller downloads but only the last ~10 days; rejected because
  past dates are a goal.

## Data source

- Bucket `https://noaa-gfs-bdp-pds.s3.amazonaws.com/`, path `gfs.YYYYMMDD/HH/atmos/gfs.tHHz.pgrb2.0p25.fFFF` plus its
  `.idx` (one line per field with its byte offset). Archive starts at `gfs.20210101/`, but runs before 2021-03-22 12z (GFS v15) sit without `atmos/` and lack LCDC/MCDC/cloud ceiling, so imports start at 2021-03-22 12z. Checked 2026-12-16 and 2026-12-18.
- Choose the file: for a past time, the cycle at or before it (00/06/12/18) and forecast hour `FFF` = the difference
  (0..5), so every hour is covered. f000 (analysis) does carry instantaneous PRATE, CRAIN, LCDC, TCDC and the ceiling
  (checked in the `.idx` of 2026-12-16 00z); in f001..f005 use the instantaneous entries ("N hour fcst"), never the
  "0-N hour ave" ones, so every hour is a snapshot; for a future time, the latest available cycle and `FFF` = hours ahead (max 120).
  If the exact file is missing, fall back to the previous cycle and say so.
- Size: wind-level heights come from the standard atmosphere (no HGT download per pressure level), and only the
  pressure levels that bracket the 10 BMS wind levels are fetched. The 25 MB figure is a target, not a hard limit
  (builder's call, 2026-12-17).
- Download only the needed fields with HTTP byte ranges taken from the `.idx` (each field is the whole globe,
  about 0.5-1 MB). Fields (names as in the `.idx`):
  `PRMSL:mean sea level`, `TMP:2 m above ground`, `HGT:surface`, `UGRD/VGRD:10 m above ground`,
  `UGRD/VGRD` and `HGT` at the pressure levels needed for the wind levels, `TCDC:entire atmosphere`,
  `LCDC:low cloud layer`, `HGT:cloud ceiling`, `VIS:surface`, `PRATE:surface`, `CRAIN:surface`, `CAPE:surface`.
- Cache: `%LOCALAPPDATA%\BMS Suite\gfs\<cycle>\<file>.<field>.grb2`; a cached field is never downloaded again.
- Only the theater's bounding box (plus a margin) is decoded into memory.

## Fields: GFS to .fmap

Per cell: cell centre to lat/lon, then bilinear interpolation on the 0.25° grid (longitude wrap handled).

| .fmap field | Source | Rule |
|---|---|---|
| 0 type (1..4) | TCDC, PRATE/CRAIN, CAPE, VIS | Sunny < 25 % total cloud and no rain; Fair 25-70 %; Poor > 70 % or light rain or VIS < 8 km; Inclement: rain >= 2 mm/h, or CAPE > 1000 J/kg with > 70 % cloud, or VIS < 3 km. Thresholds are constants in one place, to tune after the flight test. |
| 1 pressure | PRMSL | Pa to hPa. |
| 2 temperature | TMP 2 m, HGT surface | °C, reduced to sea level with 6.5 °C/km (BMS map temperatures are sea-level values: verify, see below). |
| 3-12 wind speed, 13-22 direction | UGRD/VGRD at 10 m and pressure levels | Interpolated in height to the 10 BMS wind levels; direction = where the wind blows FROM, degrees true. Speed unit: see open points. |
| 23 cloud base | HGT cloud ceiling, HGT surface | m to ft MSL, clamped to 1,000-10,000 ft; no ceiling: keep the base map value of the cell's type. |
| 24, 25, 26 cloud values | LCDC/TCDC, PRATE | Meaning to confirm (see open points): 24 likely coverage, 26 likely precipitation flag (0 Sunny/Fair, 1 Poor/Inclement in the v8 base maps). Until confirmed: take them from BMS's base map of the cell's type, as painting does today. |
| visibility (27 in v5, 28 in v8) | VIS | m to km, clamped to the range seen in base maps (about 1-60 km). |
| v8 27, 29 | | As the editor's existing v5 to v8 rule (27 = 1, 29 = cloud base). |

After the import, no smoothing pass (real data is already smooth); type borders follow the data.

## Calibration result (2026-12-17, Task 1)

Open points 1-4 are settled; see `RealWeatherFields.cs` and the field table of the 2026-12-08 design. Source: F4Wx
(github.com/syn111/f4wx, Apache-2.0), the GRIB-to-fmap converter the BMS manual names, cross-checked with the ranges of
BMS's own hourly maps. Changes to the table above that follow from it:
- wind in knots at 0/3k/6k/9k/12k/18k/24k/30k/40k/50k ft; temperature = 2 m value, no sea-level reduction;
- type rule as F4Wx defaults: cloud = max(low, middle) cover; Inclement if rain >= 2 mm/h and cloud >= 62.5 %;
  Poor if cloud >= 62.5 %; Fair if cloud >= 12.5 %; else Sunny (visibility no longer decides the type, it only
  fills the visibility field: fog without cloud stays Sunny/Fair with low visibility);
- cloud base clamp 1,200-22,000 ft; density from cloud cover in 4 bands (1/5/9/13), at least 9 for Poor/Inclement;
  size 0 for Poor/Inclement, base-map value otherwise; towering cumulus if CAPE > 1000 J/kg and cloud >= 62.5 %;
  v8 shower cumulus if towering and rain >= 2 mm/h;
- header drift (values 3 and 4) = mean 10 m wind of the map, as F4Wx does, so the weather drifts the way it really
  moves; stratus and contrail header values stay as read.

## Open points the builder must settle before writing the mapping (each with how)

1. **Wind levels and units.** Which altitudes the 10 wind levels are and whether speeds are kt or km/h. Evidence so
   far: v5 base maps hold multiples of 1.852 (5 kt = 9.26), v8 base maps hold round numbers (5, 8, 14, 18), so v5 may
   be km/h and v8 knots, or both knots. Settle by (a) the BMS Weather screen of a TE, which lists winds by altitude,
   compared with the same TE's .fmap, and (b) BMS's own `Campaign\WeatherMapsUpdates\*.fmap` (742 real-looking hourly
   maps for Korea) for value ranges.
2. **Fields 24 and 26** (and 25): ranges and correlation with type in the WeatherMapsUpdates maps. If clear, map
   coverage/precipitation from GFS; if not, keep the base-map values (table above).
3. **Temperature reference** (sea level or ground): compare WeatherMapsUpdates temperatures over high ground
   (Korea's mountains) with low ground.
4. Header values 3-10 of the .fmap stay as read.
5. **Does the map stay fixed during a flight?** Save writes `.twx` 0xF8 = 1 (`WithMapModel(1)`). The 2026-12-09 flight
   test confirmed the map at TE start and that Auto Save kept it, but not whether BMS later replaces it from
   `WeatherMapsUpdates`. Settle in the first flight test (fly more than one hour of game time over a clearly marked
   area). If BMS does replace it, stop and bring it back to the user: the fix (another flag value) needs its own test.
6. **Does BMS fly per-cell pressure and temperature?** BMS's own WeatherMapsUpdates maps vary them cell by cell, so it
   very likely does; the same flight test checks it (altimeter setting / temperature in two cells with different
   values). If it does not, only type, clouds, visibility and wind are real, and the doc says so.

Findings go into the editor's existing design doc (`2026-12-08-weather-editor-design.md`, field table) as well.

## User interface

In the TE weather window, next to Load map..., a button **Real weather...** opens a small dialog:

```
 Real weather (NOAA GFS)
 Date (UTC)  [2026-12-17]   Hour (UTC) [06]   ( ) Now
 Source: analysis 2026-12-17 06z  (or: forecast +18 h from 2026-12-16 12z)
 [Import]  [Cancel]          Downloads about 20 MB, cached afterwards.
```

- Default: today's date (UTC) at the TE's start hour (Zulu, from its .tac). A BMS TE has a day number and a time, no
  calendar date, so the date is always the user's choice and there is no season check (corrected 2026-12-17 while
  planning: the season warning in the first draft cannot be computed). The import never changes the TE's start time
  or any file other than its weather.
- Progress and Cancel while downloading; errors (no internet, file not in the archive, date before 22 March 2021) shown as
  plain messages; the map is untouched on error.
- After import: the status line says the source ("GFS 2026-12-16 00z +6 h"), the map is marked changed, Undo restores
  the previous map in one step. The user saves with Save weather (which already sets Map Model).

## Code shape (builder may adjust)

- `TerrainTool.Core/Campaign/Grib2.cs`: read one GRIB2 message (templates 3.0 and 5.3 only; any other template is a
  clear error naming the template).
- `TerrainTool.Core/Campaign/GfsSource.cs`: pick cycle/forecast hour, read `.idx`, ranged download, cache.
- `TerrainTool.Core/Campaign/RealWeather.cs`: `Fill(WeatherMap map, CampaignWorkspace ws, GfsFields f, ...)` mapping
  per the table; pure, testable without network.
- `CampaignEditor/WeatherWindow.cs` + a small dialog.

## Tests and verification

- GRIB2 reader: decode a small real GFS field kept as a test file (or a field cut to a few KB) and check known values
  at known points; error on an unsupported template.
- Cycle choice: past time, exact cycle hour, future time beyond 120 h (refused), before 2021-03-22 12z (refused).
- Mapping: synthetic fields (constant, gradient north-south, wind from the west) give the expected type, pressure,
  direction and orientation (a field higher in the north lands in row 0).
- Network test optional (skipped offline).
- Flight test by the user: import a day with a clear, known weather pattern (e.g. a front across Korea) and compare the
  clouds in BMS with a satellite picture of that hour.

## Left to the builder

Dialog layout details, cache clean-up, exact interpolation code, threading, wording of messages.
