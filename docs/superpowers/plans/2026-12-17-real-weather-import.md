# Real weather import Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A "Real weather..." button in the Campaign Editor's TE weather window fills the TE's .fmap with NOAA GFS weather for a chosen UTC date and hour.

**Architecture:** Three pure Core pieces in `TerrainTool.Core/Campaign`: a GRIB2 reader for exactly GFS's templates (3.0 grid, 5.3 packing), a GFS source (file choice, `.idx`, ranged download, cache), and the mapping GFS -> .fmap cells. The window adds a dialog, runs the download off the UI thread, pushes one undo step and marks the map changed; Save is unchanged.

**Tech Stack:** C# / .NET 8, WPF (Campaign Editor), `HttpClient`, CoreTest console tests (`Check`/`E` helpers in `TerrainTool/tests/CoreTest/Program.cs`).

**Spec:** `docs/superpowers/specs/2026-12-17-real-weather-import-design.md`

## Global Constraints

- Data only from `https://noaa-gfs-bdp-pds.s3.amazonaws.com/` (`gfs.YYYYMMDD/HH/atmos/gfs.tHHz.pgrb2.0p25.fFFF` + `.idx`); archive starts `gfs.20210101`; forecasts up to 120 h.
- Only instantaneous entries: f000 `anl`, f001..f120 `N hour fcst`; never `0-N hour ave`.
- Cache: `%LOCALAPPDATA%\BMS Suite\gfs\<yyyyMMddHH>\f<FFF>\<VAR>_<level>.grb2`; a cached field is never downloaded again.
- Nothing is written to disk except the cache until the user presses Save weather; the import is one undo step.
- .fmap orientation: row 0 = north, column 0 = west (`WeatherMap.CellCenterKm`); both v5 (28 fields) and v8 (30 fields).
- Disabled with the reason "this theater's position on Earth is not known" when `CampaignWorkspace.TheaterKnown` is false.
- Time is UTC everywhere. The import never changes the TE's start time or any non-weather file.
- Type thresholds (spec table): Sunny < 25 % total cloud and no rain; Fair 25-70 %; Poor > 70 % or light rain or VIS < 8 km; Inclement: rain >= 2 mm/h, or CAPE > 1000 J/kg with > 70 % cloud, or VIS < 3 km. Constants in one place.
- Cloud base: m -> ft MSL, clamped 1,000-10,000 ft; no ceiling -> base map value. Visibility m -> km clamped to 1-60 km.
- No GDAL in the Campaign Editor. Commit as Danguard63; nothing pushed.

## Review Focus

1. Theater crossing the antimeridian or longitudes < 0 (Balkans 16°E fine, but a western-hemisphere theater like US Southwest at -114°): bilinear lookup must wrap longitude 0..360 correctly. Test in Task 2.
2. A GFS field with a missing-value bitmap or a constant field (e.g. CRAIN all 0, reference value only, 0 bits): decoder must return the constant, not crash. Test in Task 2.
3. Network failure half-way (some fields cached, one 404/timeout): map untouched, a plain message, next try re-uses the cached fields. Test in Task 3.
4. "Now" chosen when the latest cycle is not yet published (first ~5 h after 00/06/12/18): fall back to the previous cycle with a longer forecast hour, and say so. Test in Task 3.
5. Cancel during download: no map change, no partial cache file left behind (write to `.tmp`, rename when complete). Test in Task 3.

---

### Task 1: Calibrate the .fmap fields against BMS's own hourly maps

Settles spec open points 1-4 before any mapping is written. Output is evidence, constants and a doc update.

**Files:**
- Create: `TerrainTool/tests/CoreTest/WeatherStats.cs` (a `--weather-stats <folder>` mode, like `--weather-orient`)
- Modify: `TerrainTool/tests/CoreTest/Program.cs` (dispatch the new mode)
- Modify: `docs/superpowers/specs/2026-12-08-weather-editor-design.md` (field table: confirmed meanings)
- Create: `TerrainTool/src/TerrainTool.Core/Campaign/RealWeatherFields.cs`

**Interfaces:**
- Produces: `public static class RealWeatherFields` with `public static readonly double[] WindLevelsFt` (10 values), `public static bool WindKnotsInV8`, `public static bool WindKnotsInV5`, `public static bool TemperatureIsSeaLevel`, `public static bool CoverageKnown` (field 24), `public static bool PrecipFlagKnown` (field 26); each with a `///` line citing the evidence.

- [ ] **Step 1:** Write `--weather-stats` that reads every `.fmap` in a folder and prints, per field: min / max / distinct-value count; per type 1..4: mean of fields 1, 2, 3, 12, 23, 24, 25, 26, visibility; the correlation of field 24 with type and of field 26 with type; whether wind speeds are multiples of 1.852; for field 2, mean temperature in the 10 % of cells with the highest Korea terrain vs the 10 % lowest (terrain from the theater's `Terrain\HeightMap` via the existing reader used by Terrain Tool, or skip with a note if not readable).
- [ ] **Step 2:** Run it on Korea and Balkans.
  Run: `dotnet run -c Release --project TerrainTool/tests/CoreTest -- --weather-stats "C:\Falcon BMS 4.38\Data\Campaign\WeatherMapsUpdates"` (and the Balkans add-on folder)
  Expected: a table; record it in the ledger.
- [ ] **Step 3:** Wind levels: look for the altitudes in the BMS manuals (`C:\Falcon BMS 4.38\Docs\00 BMS Manuals`, weather chapter) and in the header values 3-10. If neither settles them, ask the user for a screenshot of a TE's BMS Weather screen (winds table) and compare with that TE's .fmap. Do not guess: until settled, `WindLevelsFt` is the documented value, or the task stops with the question.
- [ ] **Step 4:** Fill `RealWeatherFields` from the evidence; where a meaning stays unclear set its `...Known` flag false (Task 4 then keeps the base-map value). Update the 2026-12-08 field table.
- [ ] **Step 5:** Run the full CoreTest. Expected: same results as before (3 known "interchange to Balkans" failures only).
- [ ] **Step 6:** Commit `test: weather map statistics; confirm .fmap field meanings`.

### Task 2: GRIB2 reader (templates 3.0 and 5.3) and GribField lookup

**Files:**
- Create: `TerrainTool/src/TerrainTool.Core/Campaign/Grib2.cs`
- Create: `TerrainTool/tests/CoreTest/Data/gfs_1p00_prmsl_2026121600_f000.grb2` (bytes 0-74788 of `gfs.20261216/00/atmos/gfs.t00z.pgrb2.1p00.f000`; confirm template 5.3 first, else pick a 1p00 field that uses it)
- Create: `TerrainTool/tests/CoreTest/Data/gfs_0p25_prmsl_2026121600_f000.grb2` (bytes 0-871529 of the 0p25 file) only if under 1 MB, else download it in the test into the scratch cache and skip offline
- Modify: `TerrainTool/tests/CoreTest/Program.cs`, `CoreTest.csproj` (copy Data files)

**Interfaces:**
- Produces:
  - `public sealed class GribField { string Key; int Nx, Ny; double Lat1, Lon1, DLat, DLon; float[] Values; float? Missing; double At(double lat, double lon); }` — row-major from (Lat1, Lon1); `DLat` signed (GFS: Lat1 = 90, DLat = -0.25); `At` = bilinear with longitude wrap to [0, 360), NaN if any corner is missing.
  - `public static class Grib2 { public static GribField Read(ReadOnlySpan<byte> message, string key); }` — one message (`GRIB` .. `7777`), edition 2; sections 3 (template 0 only), 5 (template 3 only, with spatial differencing order 1 or 2), 6 (bitmap 255 = none, 0 = present), 7. Any other template: `NotSupportedException($"GRIB2 {what} template {n} is not supported")`.

- [ ] **Step 1: Write the failing tests** (in Program.cs, `E("grib ...", ok)` style):
  - 1p00 PRMSL: `Nx == 360`, `Ny == 181`, `Lat1 == 90`, `DLon == 1`; all values between 90000 and 110000 Pa; mean between 100500 and 101800.
  - 0p25 vs 1p00 at 20 points on whole degrees (spread over the globe): `|v025.At(lat,lon) - v100.At(lat,lon)| < 150` Pa.
  - Longitude wrap: `At(10, -114) == At(10, 246)` and `At(0, 359.9)` lies between the values at 359 and 0.
  - Constant field: a hand-built message with 0 bits per value and reference value 3.5 decodes to all 3.5 (build the bytes in the test with a small helper).
  - Unsupported: the same message with section 5 template changed to 40 throws `NotSupportedException` whose message contains "template 40".
- [ ] **Step 2:** Run CoreTest; expected: these lines FAIL (type missing -> build error first; make them compile with a stub that throws, then FAIL).
- [ ] **Step 3:** Implement per WMO GRIB2 template 5.3 (group widths/lengths, reference, decimal and binary scale, spatial differencing with first values and overall minimum). Values = (R + X * 2^E) / 10^D.
- [ ] **Step 4:** Run CoreTest; expected: all new lines OK, nothing else changes.
- [ ] **Step 5:** Commit `feat(core): GRIB2 reader for GFS fields`.

### Task 3: GFS source: file choice, .idx, ranged download, cache

**Files:**
- Create: `TerrainTool/src/TerrainTool.Core/Campaign/GfsSource.cs`
- Modify: `TerrainTool/tests/CoreTest/Program.cs`

**Interfaces:**
- Consumes: `Grib2.Read`, `GribField` (Task 2).
- Produces:
  - `public sealed record GfsFile(DateTime CycleUtc, int Hour) { string Url; string Describe(); }` — `Describe()` gives "analysis 2026-12-17 06z" for hour 0, "forecast +18 h from 2026-12-16 12z" otherwise.
  - `public static GfsFile GfsSource.Choose(DateTime wantedUtc, DateTime nowUtc)` — latest published cycle = floor6(now - 5 h); wanted <= latest + 5 h: cycle = min(floor6(wanted), latest), hour = wanted - cycle; else cycle = latest, hour = wanted - latest. Throws `ArgumentOutOfRangeException` with a plain message for wanted < 2021-01-01 00z or hour > 120. Minutes are rounded to the nearest hour first.
  - `public sealed record IdxEntry(int Number, long Offset, long? End, string Var, string Level, string Kind)` and `public static List<IdxEntry> GfsSource.ParseIdx(string text)` (End = next entry's Offset - 1, null for the last).
  - `public sealed class GfsSource(string cacheDir, HttpMessageHandler? handler = null)` with `Task<Dictionary<string, GribField>> FetchAsync(GfsFile file, IReadOnlyList<(string Var, string Level)> fields, IProgress<string>? progress, CancellationToken ct)`; key = `"VAR:level"`; picks the entry whose Kind is `anl` (hour 0) or `{hour} hour fcst`; a missing entry is an `InvalidDataException` naming the field and file.

- [ ] **Step 1: Write the failing tests:**
  - `Choose(2024-07-01 07:00, now 2026-12-17 12:00)` -> cycle 2024-07-01 06z, hour 1.
  - `Choose(2024-07-01 06:00, ...)` -> 06z, hour 0. `Choose(2024-07-01 05:40, ...)` rounds to 06:00 -> 06z, hour 0. `Choose(2024-07-01 05:20, ...)` -> 00z, hour 5.
  - Now = 2026-12-17 03:00 (00z not yet published): `Choose(now)` -> 2026-12-16 18z, hour 9.
  - Future: now 2026-12-17 12:00, wanted 2026-12-19 12:00 -> cycle 2026-12-17 06z, hour 54. Wanted +6 days -> throws. Wanted 2020-12-31 -> throws.
  - `ParseIdx` on the three f003 lines `"593:426812236:d=2026121600:PRATE:surface:3 hour fcst:"`, `"595:428164035:d=2026121600:PRATE:surface:0-3 hour ave fcst:"`, `"604:430127313:d=2026121600:CRAIN:surface:3 hour fcst:"` -> 3 entries, first End = 428164034, Kind of second = "0-3 hour ave fcst".
  - Fetch with a fake `HttpMessageHandler` that serves an `.idx` and the 1p00 fixture bytes for the matching `Range` header: returns the field; the request had `Range: bytes=<offset>-<end>`; a second Fetch makes no HTTP request (cache).
  - Fake handler returning 404 for the second of two fields: `FetchAsync` throws, the first field is in the cache, no `.tmp` file remains.
  - Cancel the token from the progress callback after the first field: `OperationCanceledException`, no `.tmp` file remains.
- [ ] **Step 2:** Run; expected FAIL.
- [ ] **Step 3:** Implement. Write each field to `<name>.tmp` and `File.Move` to the final name when complete. `HttpClient` timeout 60 s per request.
- [ ] **Step 4:** Run; expected all OK. Then one real run (manual, not in CoreTest): fetch `PRMSL:mean sea level` for 2026-12-16 00z f000 into the scratch cache and print the value at Seoul (37.5, 127.0): a plausible 1000-1050 hPa.
- [ ] **Step 5:** Commit `feat(core): GFS source with ranged download and cache`.

### Task 4: Map GFS fields onto a .fmap

**Files:**
- Create: `TerrainTool/src/TerrainTool.Core/Campaign/RealWeather.cs`
- Modify: `TerrainTool/tests/CoreTest/Program.cs`

**Interfaces:**
- Consumes: `GribField`, `RealWeatherFields` (Task 1), `WeatherMap`, `WeatherBase` (existing: `Has(type)`, used by `WeatherMap.SetCell`), `TheaterGrid.ToLatLon(xMeters, yMeters)`.
- Produces:
  - `public static IReadOnlyList<(string Var, string Level)> RealWeather.Fields` — the spec list, with pressure levels only those bracketing `RealWeatherFields.WindLevelsFt` (standard atmosphere heights, no HGT per level).
  - `public static int RealWeather.TypeOf(double totalCloudPct, double rainMmH, double capeJkg, double visKm)` — the Global Constraints thresholds.
  - `public static RealWeatherResult RealWeather.Fill(WeatherMap map, TheaterGrid grid, double theaterKm, IReadOnlyDictionary<string, GribField> f, WeatherBase bases)` where `record RealWeatherResult(Dictionary<int,int> TypeCounts, List<string> Notes)`. Per cell: lat/lon of `CellCenterKm`; type via `TypeOf`; if `bases.Has(type)` is false use the nearest type it has (and note it); first `SetCell(x, y, type, bases)` (fills clouds/visibility from the base map), then overwrite pressure (Pa -> hPa), temperature (2 m, reduced to sea level with 6.5 °C/km if `TemperatureIsSeaLevel`), winds (10 levels, speed in the unit Task 1 found for the map version, direction FROM in degrees true, 0..360), cloud base (clamped, only when a ceiling exists), visibility (clamped), and fields 24/26 only when their `...Known` flag is true. No smoothing. A cell whose source is NaN keeps the base-map values and counts in a note.

- [ ] **Step 1: Write the failing tests** (synthetic `GribField`s on a 0.25° grid covering Korea, built in the test):
  - Uniform 101300 Pa, 15 °C at sea level, 0 % cloud, no rain -> every cell type 1, pressure 1013.0 ± 0.05.
  - Pressure field rising to the north (100000 at 33°N, 102000 at 44°N) -> row 0 mean pressure > last row mean pressure (orientation).
  - Wind U = +10 m/s, V = 0 at all levels -> direction 270 ± 0.5 at every level; speed = 19.44 kt (or its km/h equivalent per Task 1) ± 0.05.
  - `TypeOf(10, 0, 0, 50) == 1`, `TypeOf(50, 0, 0, 50) == 2`, `TypeOf(80, 0, 0, 50) == 3`, `TypeOf(20, 0.5, 0, 50) == 3`, `TypeOf(20, 2.5, 0, 50) == 4`, `TypeOf(80, 0, 1500, 50) == 4`, `TypeOf(10, 0, 0, 2) == 4`.
  - Ceiling 6000 m -> field 23 == 10000 (clamped); visibility 100000 m -> 60 km.
  - Same inputs on a v5 and a v8 map: identical type plane; v8 fields 27 == 1 and 29 == field 23.
  - A NaN cell keeps its base-map pressure and the result has a note.
- [ ] **Step 2:** Run; expected FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run; expected all OK. Manual check: with real fields fetched in Task 3 for 2026-12-16 00z, fill a copy of a Korea TE map in memory and print TypeCounts and pressure range (expect 990-1045 hPa).
- [ ] **Step 5:** Commit `feat(core): fill a TE weather map from GFS fields`.

### Task 5: "Real weather..." in the TE weather window

**Files:**
- Create: `CampaignEditor/src/CampaignEditor/RealWeatherDialog.cs`
- Modify: `CampaignEditor/src/CampaignEditor/WeatherWindow.cs` (button next to "Load map…", `ImportReal()` method, status text)

**Interfaces:**
- Consumes: `GfsSource`, `GfsSource.Choose`, `RealWeather.Fields`, `RealWeather.Fill`, `CampaignStartTime`/`CampaignDoc.CurrentTime` for the TE's Zulu start hour.
- Produces: nothing for later tasks.

- [ ] **Step 1:** Dialog: Date (DatePicker, UTC), Hour (0-23), "Now" checkbox, a source line that updates live with `Choose(...).Describe()` (or the out-of-range message, Import disabled), the note "Downloads about 20 MB, cached afterwards.", Import / Cancel. Default: today (UTC) at the TE's start hour.
- [ ] **Step 2:** `ImportReal()`: button disabled with tooltip "this theater's position on Earth is not known" when `!_ws.TheaterKnown`, or when no map/base map is loaded (same rule as the brushes). On Import: progress text + Cancel in the window's status area, `await FetchAsync` off the UI thread, then on the UI thread `_undoStack.Push(_map.Clone())`, `RealWeather.Fill(...)`, `Changed("Real weather: GFS <Describe()> — Sunny n, Fair n, Poor n, Inclement n")`. Any exception: message box with the plain message, map untouched, nothing pushed on the undo stack.
- [ ] **Step 3:** Build Campaign Editor; expected 0 errors. Copy to `C:\BMS Suite` (scratchpad `cp.py`) and build there.
- [ ] **Step 4:** Try in the app on Korea (a copy of a stock TE, never the user's own): import 2026-12-16 00z, see the map change, Undo restores it, Save weather writes the .fmap/.twx into the test copy only; reopen and the map is there. Then delete the test copy. Screenshot for the user.
- [ ] **Step 5:** Run the full CoreTest (3 known failures only). Commit `feat(campaign-editor): import real weather (NOAA GFS) into a TE weather map`.

### Task 6: Flight test (user) and wrap-up

- [ ] **Step 1:** Prepare a test TE copy ("wx real") with a day that has a clear front over Korea, and tell the user what to look for: clouds/rain where the satellite picture of that hour has them; altimeter / temperature differ between two named bases; after more than one hour of game time the weather is still the imported one (spec open points 5 and 6).
- [ ] **Step 2:** Record the result in the spec (open points 5, 6). If BMS replaces the map in flight, stop and bring it to the user.
- [ ] **Step 3:** Delete the test TE files after the user's OK. Release notes entry for the next version under `## Campaign Editor` (**New:**).
