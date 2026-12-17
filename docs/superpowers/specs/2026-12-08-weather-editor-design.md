# TE weather editor (Campaign Editor) — design

Date: 2026-12-08. Status: draft for approval (builder check done).

## Why

A Tactical Engagement (TE, `.tac`) keeps its weather in two files next to it in the theater's `Campaign` folder: `<name>.twx` (settings, including the weather *model*) and `<name>.fmap` (the weather map). BMS's own Weather screen is easy to get wrong: picking "Sunny" in the map list only matters when the model is *Map Model*. With the model left on *Deterministic* the TE flies Fair everywhere (this happened with `building.tac`: `.twx` model 2, `.fmap` all Fair). BMS also gives no way to place weather by area: a map is loaded whole.

The user wants to: **pick a TE, see the weather it really has, change it — the whole theater or zones painted cell by cell — and save it so BMS uses it.**

## Goals

- Open any TE of the current theater and show its saved weather: model, and the map as a grid over the theater map, coloured by weather type.
- Change it:
  - fill the whole theater with one type (Sunny / Fair / Poor / Inclement);
  - load a whole map (a base map or another TE's `.fmap`);
  - paint zones with a brush of a type.
- Inspect one cell and edit its values by hand.
- Save `.fmap` + `.twx` so the TE uses *Map Model* and this map, with a backup of the files it replaces.

## Non-goals

- Weather evolution over time (`WeatherMapsUpdates\*.fmap`): untouched; the editor sets the starting map only.
- Real-world weather import (GRIB/METAR): community tools exist.
- Campaign (`SaveN.cam`) weather: TEs only for now.
- Editing the other `.twx` settings (turbulence, wind model, shifts, date…): kept as they are.
- A brush per value (pressure brush, wind brush…): rejected approach B, see below.

## Anti-goals (a failure even if it "works")

- BMS still flies the old weather after saving (model not switched, wrong file, wrong grid orientation).
- A file BMS cannot read, or a crash at TE load.
- Silent overwrite of a user's TE weather without a backup.
- Hard steps in the weather (pressure/temperature/wind jumps between neighbouring cells) that show up as unrealistic wind shear or altimeter jumps.

## Approaches considered

- **A — paint the weather type; the cell's other values follow that type (chosen).** Pressure and temperature come from the TE's own per-type settings in its `.twx` (what the user set in BMS's Weather screen), cloud values from BMS's base map of that type, and the wind stays as the cell had it. A blend at zone borders smooths pressure, temperature and wind. A cell inspector allows hand edits. Simple to use, values stay plausible. (See "Values of a painted cell" below.)
- **B — one brush per value** (type, pressure, temperature, wind per altitude, clouds, visibility). Full control, but much more to build and to use, and it needs every field's meaning known for sure. Rejected for now.
- **C — real-world weather from external data.** Out of scope: existing community tools.

The user chose **A**.

## The files (as found in the BMS 4.38 files)

### `.fmap`

Little-endian. **Header: 11 × int32 = 44 bytes**:

| # | Value seen | Meaning |
|---|---|---|
| 0 | 5 or 8 | version |
| 1, 2 | 59, 59 (Korea, Balkans, Israel) / 118, 118 (Mideast128) | grid width, height (cells) |
| 3–10 | e.g. `45, 21.0f, 35000, 30000, 34000, 28000, 25000, 20000` | not identified (likely altitude layers); **preserve as read** |

Then **field planes**: all cells of field 0, then all cells of field 1, and so on (`width × height` values of 4 bytes each). Cell order inside a plane and the plane's orientation on the theater (which corner is cell 0) must be **verified** (see Open points).

| Field | Type | Meaning |
|---|---|---|
| 0 | int32 | weather type: 1 Sunny, 2 Fair, 3 Poor, 4 Inclement |
| 1 | float | pressure (hPa / mb, e.g. 1006.8) |
| 2 | float | temperature (°C) |
| 3–12 | float | wind speed at 10 altitude levels (kt) |
| 13–22 | float | wind direction at the same 10 levels (degrees, from) |
| 23 | float | cumulus base (ft), e.g. 5000 |
| 24 | int32 | cloud value (5, 9 seen; likely coverage) |
| 25 | float | cloud value (3.0 seen; likely cumulus size) |
| 26 | int32 | flag (0 seen; likely towering / showers) |
| v5: 27 | float | visibility (km, e.g. 59.98) |
| v8: 27 | int32 | new in v8 (1 seen) |
| v8: 28 | float | visibility (km) |
| v8: 29 | float | new in v8 (ft, e.g. 5000 / 2500 / 10000) |

So **v5 = 28 fields (112 bytes per cell), v8 = 30 fields (120 bytes per cell)**. File size = 44 + cells × (28 or 30) × 4. The base maps shipped in Korea/Balkans/Israel are v5; the maps BMS writes next to a TE are v8; Mideast128 ships v8.

When BMS saves a TE whose loaded map was the v5 `Sunny.fmap`, the v8 copy has fields 0–26 identical, field 27 = 1, field 28 = visibility (close to but not equal to the v5 value), field 29 = the cumulus base (field 23). The editor uses the same rule to convert a v5 cell to v8: **v8[0..26] = v5[0..26], v8[27] = 1, v8[28] = v5[27], v8[29] = v5[23]**.

Field meanings marked "likely" are shown as raw values in the inspector until confirmed; approach A copies them as a block, so their meaning does not change what gets written.

**Confirmed 2026-12-17** (F4Wx `fmap.h`, Apache-2.0, plus the ranges of BMS's own WeatherMapsUpdates maps; see
`RealWeatherFields.cs`): header 3 = drift heading (int, deg), 4 = drift speed (float, kt), 5 = stratus layer Z Fair,
6 = stratus layer Z Inclement, 7-10 = contrail layer per type (ft). Fields: 3-12 wind speed in **knots** at 0 (10 m),
3,000, 6,000, 9,000, 12,000, 18,000, 24,000, 30,000, 40,000, 50,000 ft; 13-22 direction FROM (deg); 23 cumulus base
(ft MSL); 24 cumulus density (1 few, 5 scattered, 9 broken, 13 overcast); 25 cumulus size (0 congestus .. 5 humilis);
26 towering cumulus (0/1); v5 27 = visibility (km); v8 27 = shower cumulus (0/1), 28 = visibility (km), 29 = fog layer
altitude (ft). Temperature is the 2 m air temperature.


### `.twx`

728 bytes in 4.38 (version 8 at offset 0). Compared between TEs saved with *Map Model* (`suwon`, `strike effect`) and with *Deterministic* (`building`):

- offset `0xD4` (int32) = weather model: **3 = Map Model**, 2 = Deterministic (1 presumably Probabilistic);
- offset `0xF8` (int32) = 1 in the Map Model TEs, 0 in `building`. Meaning not confirmed (possibly "map loaded" or "map updates"). To verify in game.
- offset `0x2B8`: 4 × int32 = temperature (°C) per type, Sunny, Fair, Poor, Inclement (e.g. 21, 15, 13, 11);
- offset `0x2C8`: 4 × int32 = pressure (hPa) per type, same order (e.g. 1020, 1013, 1005, 994). `building.fmap` (all Fair) has exactly 1013 hPa / 15 °C in every cell, the Fair values of `building.twx`;
- all other differing bytes are UI weather settings and are kept.

The editor writes the `.twx` by **reading the existing one and changing only `0xD4` to 3 (and `0xF8` as verification decides)**.

### TEs with no `.twx` / `.fmap`

Several TEs have none (BMS's `Te_New.tac`, many Mideast tests, Korea `TE_BMS_*` have `.twx` but no `.fmap`). Saving then needs a `.twx` template: the builder takes a `.twx` from another TE of the same theater (preferring a Map Model one), switches the model, and tells the user which file it came from. If the theater has no `.twx` at all, the editor says the weather must be saved once in BMS first. Without an `.fmap`, the editor starts from a whole-theater Fair map (BMS's default type) built from the base map.

## Values of a painted cell (builder check, settled)

BMS's base maps do not vary pressure and temperature by cell (`Sunny.fmap` is 1030 hPa / 28 °C everywhere), and BMS itself fills a TE's map from the `.twx` per-type settings. So when a cell gets type *T* (paint, fill or load):

- **type** = *T*;
- **pressure, temperature** = the TE `.twx` values for *T* (`0x2C8`, `0x2B8`); when there is no `.twx`, the base map's values for *T*;
- **wind** (speeds and directions, 10 levels) = unchanged from the cell's current value; for a brand-new map, the base map's wind for that cell;
- **cloud and visibility fields** (23 onwards) = the base map of *T* at that cell, converted to the file's version.

**Smoothing:** after each stroke, pressure, temperature and wind (as vectors) are blended over a band of 3 cells on each side of a type border, weighted by distance, so Sunny next to Inclement (up to ~26 hPa / 10 °C apart) changes gradually. Type and cloud fields stay as painted. "Load map…" copies every field as it is and does not smooth.

## Where the files are (builder check, settled)

- The TE list is built like the other "Theater files" windows: the `.tac` files of the workspace's search folders in order (the Campaign Editor's own edits folder first, then BMS's Campaign folder, or the project's folders for a Terrain Tool project); the first one found wins.
- **Save writes `.twx` + `.fmap` next to the `.tac` it was found with.** In BMS's Campaign folder: BMS must be closed, backup first. In the edits folder or a project: written there; for a project, also refreshed in the project's `Output\Install\<add-on>\Campaign` copy when that `.tac` exists there, so a later project install does not bring back the old weather.
- A backup of a file that did not exist records that, so Restore removes the new file.

## Grid placement (verified)

The grid covers the whole theater edge to edge (cell = theater size / grid size: 1024 km / 59 ≈ 17.4 km in Korea, 2048 km / 118 ≈ 17.4 km in Mideast128). **Row 0 is the north edge and column 0 the west edge**; cell index = row × width + column. Verified against BMS's own preview images of the weather maps (`Campaign\WeatherMapsUpdates\Weather Maps Previews@000.png` against `100000.fmap`: the Sunny area over the Yellow Sea and the Fair patches in the north and south-east line up only with this orientation). `WeatherMap.CellCenterKm` / `CellAtKm` hold it in one place; CoreTest pins it. A test TE (`wx orient`, Inclement around cell (2, 2) = north-west, Poor around (40, 10) = north-east of centre) confirms it in BMS as the last acceptance check.

## The window

In the Campaign Editor, **Theater files → TE weather (.fmap)…**, next to "Campaign triggers (.tri)…".

```
+-- TE weather – Korea ---------------------------------------------------------+
| TE [building.tac        v]  Saved: Deterministic model (BMS ignores the map)  |
|                             Map: v8, 59×59, Fair 3481                         |
| Brush: (o) Sunny ( ) Fair ( ) Poor ( ) Inclement   Size [3 v] cells           |
| [Fill all] [Load map…] [Smooth borders: on]  [Undo]                           |
| +------------------------------------------+  Cell 23, 41  (38.1N 127.4E)    |
| |   theater map with the 59×59 grid,       |  Type      Fair                  |
| |   cells coloured by type, drag to paint  |  Pressure  1013.0 hPa            |
| |                                          |  Temp      15.0 °C               |
| |                                          |  Wind      10 levels: kt / deg   |
| |                                          |  Clouds    base 5000 ft …        |
| +------------------------------------------+  Visibility 60 km                |
| Status: 312 cells changed.                           [Save into BMS] [Close]  |
+-------------------------------------------------------------------------------+
```

- **TE list:** the `.tac` files of the theater's Campaign folder (BMS's own folder for installed theaters, as the other "Theater files" windows do).
- **Saved state line:** the model in words, with a warning when it is not Map Model ("BMS ignores the map"), plus the map's version, size and count of cells per type.
- **Map:** the theater map image the Campaign Editor already shows, with the grid drawn over it and cells tinted by type (legend). Click or drag to paint with the brush; size 1/3/5 cells.
- **Fill all:** every cell gets the brush type (values from that base map).
- **Load map…:** pick a base map or another TE's `.fmap` of the same grid size; replaces the whole map.
- **Smooth borders:** after a paint stroke, cells within 2 of a type border get pressure, temperature and wind (speed and direction, as vectors) averaged with their neighbours; type and clouds stay as painted.
- **Cell inspector:** every field of the selected cell; numeric fields editable; unidentified fields shown raw.
- **Undo:** stroke by stroke.
- **Save into BMS:** BMS must be closed (same check as the other install actions). Backs up the current `.twx`/`.fmap` with the Suite's existing backup mechanism, writes the `.fmap` in the TE's version (v8 when new), sets the `.twx` model to Map Model, then re-reads both files and shows the saved state line again as confirmation.

## Code layout

- `TerrainTool.Core/Campaign/WeatherMap.cs`: read/write `.fmap` (v5 and v8), v5→v8 conversion, per-cell access, fill/paint/smooth operations, type counts. No UI.
- `TerrainTool.Core/Campaign/WeatherSettings.cs`: read the `.twx` model, write it back with the model changed.
- `CampaignEditor/WeatherWindow.cs`: the window above.
- `CoreTest`: round-trip of every shipped `.fmap` (read → write → identical bytes), v5→v8 conversion against BMS's own `Sunny.fmap` → `suwon.fmap` pair, `.twx` model change touching only the expected bytes, paint + smooth on a small grid.

## Open points to verify (before or during building)

1. **Grid orientation and coverage:** settled, see "Grid placement".
2. **`.twx` offset 0xF8:** whether it must be 1 for the map to be used, or whether it turns on time evolution (WeatherMapsUpdates). Verify in game with both values.
3. **Base map vs. time of day:** whether BMS adjusts pressure/temperature from the map by time of day, or uses them as written.
4. Meaning of fmap header values 3–10 and of the "likely" fields: shown raw until confirmed.

## Left to the builder

Colours, exact control layout, brush shapes, undo depth, how the theater map image is obtained (reuse the Campaign Editor's map view or its texture), file-picker filters.
