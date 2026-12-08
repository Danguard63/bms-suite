# TE Weather Editor Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A Campaign Editor window that shows a TE's saved weather and lets the user fill, load or paint it cell by cell, then saves `.fmap` + `.twx` so BMS uses it (Map Model).

**Architecture:** Two pure classes in `TerrainTool.Core/Campaign` (`WeatherMap` for `.fmap`, `WeatherSettings` for `.twx`) do all file work and editing operations and are covered by CoreTest against the real BMS files. A WPF window `WeatherWindow` in the Campaign Editor draws the grid over the theater photo overview and calls them. An in-game check of the grid placement comes before the window.

**Tech Stack:** C# / .NET 8, WPF (code-only windows, no XAML, like the other Campaign Editor windows), CoreTest console runner.

**Spec:** `docs/superpowers/specs/2026-12-08-weather-editor-design.md`

## Global Constraints

- Read-only use of `C:\Falcon BMS 4.38` in tests; tests never write there.
- Never write into BMS's `Data\Art`, `Data\Sounds` or the shared `Terrdata\objects`. Writing a TE's `.twx`/`.fmap` in a theater's `Campaign` folder is allowed only from Save, with BMS closed and a backup first.
- `.fmap` layout: 44-byte header (11 × int32: version, width, height, 8 values preserved as read), then field planes; v5 = 28 fields, v8 = 30 fields; types 1 Sunny, 2 Fair, 3 Poor, 4 Inclement.
- v5 → v8 cell: `v8[0..26] = v5[0..26]`, `v8[27] = 1`, `v8[28] = v5[27]`, `v8[29] = v5[23]`.
- `.twx`: model int32 at `0xD4` (3 = Map Model), int32 at `0xF8` (1 in Map Model TEs), temperatures 4 × int32 at `0x2B8`, pressures 4 × int32 at `0x2C8` (order Sunny, Fair, Poor, Inclement).
- Painted cell: type = T; pressure/temperature = `.twx` values for T (base map values if no `.twx`); wind unchanged (base map wind for a new map); fields 23+ = base map of T at that cell, converted to the file's version.
- Smoothing: pressure, temperature, wind (as vectors) over 3 cells each side of a type border, distance-weighted; type and fields 23+ untouched. Load map does not smooth.
- UI text and code comments in English, neutral: describe what BMS does, never how it was found out.
- Commits as Danguard63 `<82715658+Danguard63@users.noreply.github.com>` with trailer `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. No push without the user's word.
- Changed files are copied to `C:\BMS Suite` with CRLF + UTF-8 BOM; build each program with `dotnet build` (not build-all.bat).

## Review Focus

1. A TE whose `.fmap` grid size differs from the base maps (Mideast128 118×118 vs a 59×59 map picked in Load map…): must be refused with a message, never written.
2. A TE with no `.twx` in a theater with no `.twx` at all: Save must stop with "save the weather once in BMS first", not write a half file.
3. Smoothing near the grid edge and at a single painted cell: no index errors, no NaN, wind direction wraps correctly (350° and 10° average to 0°, not 180°).
4. Saving twice in a row: the second backup must not overwrite the first's original, and Restore of a newly created `.fmap` must delete it.
5. Base maps missing for one type (a theater shipping only some of Sunny/Fair/Poor/Inclement): that brush is disabled with a tooltip, the others still work.

---

### Task 1: `WeatherMap` — read, write, convert

**Files:**
- Create: `TerrainTool/src/TerrainTool.Core/Campaign/WeatherMap.cs`
- Test: `TerrainTool/tests/CoreTest/Program.cs` (new block "weather map:")

**Interfaces:**
- Produces:
  - `public sealed class WeatherMap { int Version; int Width; int Height; int[] HeaderExtra /*8*/; int FieldCount; uint[][] Planes /*[field][cell] raw 32-bit*/ }`
  - `static WeatherMap Read(string path)` (throws `InvalidDataException` on wrong size/version)
  - `void Write(string path)`; `byte[] ToBytes()`
  - `WeatherMap ToVersion(int version)` (5→8 by the rule; 8→8 copy; 8→5 not supported → throws)
  - `int Type(int x, int y)`; `float Pressure(int x,int y)`; `float Temperature(int x,int y)`; `float WindSpeed(int level,int x,int y)`; `float WindDir(int level,int x,int y)`; `float Visibility(int x,int y)`
  - `int Index(int x, int y)` — the single place mapping grid x/y to the cell index (Task 4 may change it)
  - `Dictionary<int,int> TypeCounts()`
  - `static string? BaseMapPath(string campaignDir, int type)` (case-insensitive `Sunny/Fair/Poor/Inclement.fmap`)

- [ ] **Step 1: Write failing tests**
  - every `*.fmap` under `C:\Falcon BMS 4.38\Data\**\Campaign` (not `WeatherMapsUpdates`, cap 200 files) round-trips: `ToBytes()` equals the file bytes;
  - `Read("Campaign\\Sunny.fmap").ToVersion(8)` equals `suwon.fmap` in every plane except plane 28 (visibility), and its header extra values equal;
  - `building.fmap`: `TypeCounts()` = `{2: 3481}`, `Pressure(0,0)` = 1013, `Temperature(0,0)` = 15;
  - Mideast128 `Fair.fmap`: Width = Height = 118, Version = 8.
- [ ] **Step 2:** run `dotnet run -c Release` in `TerrainTool/tests/CoreTest`; expected: build error (no `WeatherMap`).
- [ ] **Step 3:** implement `WeatherMap.cs`.
- [ ] **Step 4:** run CoreTest; expected: all "weather map:" lines OK; the only FAIL lines are the 3 known "interchange to Balkans".
- [ ] **Step 5:** commit "Weather map (.fmap) reader/writer".

### Task 2: `WeatherSettings` — the `.twx`

**Files:**
- Create: `TerrainTool/src/TerrainTool.Core/Campaign/WeatherSettings.cs`
- Test: CoreTest block "weather settings:"

**Interfaces:**
- Produces:
  - `public sealed class WeatherSettings { byte[] Raw; int Version; int Model; int MapFlag /*0xF8*/; int[] TypeTemperature /*4*/; int[] TypePressure /*4*/; }`
  - `static WeatherSettings Read(string path)` (throws on size ≠ 728 or version ≠ 8)
  - `static string ModelName(int model)` → "Probabilistic" (1), "Deterministic" (2), "Map Model" (3), else "model n"
  - `WeatherSettings WithMapModel(int mapFlag)` — copy with `0xD4` = 3 and `0xF8` = `mapFlag`
  - `void Write(string path)`

- [ ] **Step 1: Write failing tests**
  - `building.twx`: Model = 2, MapFlag = 0, TypeTemperature = {21,15,13,11}, TypePressure = {1020,1013,1005,994};
  - `suwon.twx`: Model = 3, MapFlag = 1;
  - `building.twx`.`WithMapModel(1)`: bytes differ from the original only at `0xD4..0xD7` and `0xF8..0xFB`;
  - `ModelName(3)` = "Map Model".
- [ ] **Step 2:** run CoreTest; expected: build error.
- [ ] **Step 3:** implement.
- [ ] **Step 4:** run CoreTest; expected: "weather settings:" lines OK.
- [ ] **Step 5:** commit "Weather settings (.twx): model and per-type values".

### Task 3: Editing operations

**Files:**
- Modify: `TerrainTool/src/TerrainTool.Core/Campaign/WeatherMap.cs`
- Test: CoreTest block "weather edit:"

**Interfaces:**
- Consumes: Task 1 `WeatherMap`, Task 2 `WeatherSettings`.
- Produces:
  - `public sealed class WeatherBase { static WeatherBase Load(string campaignDir, WeatherSettings? twx, int version, int width, int height); bool Has(int type); }` — the four base maps (converted to `version`) plus the `.twx` per-type pressure/temperature
  - `void SetCell(int x, int y, int type, WeatherBase b)` — the "painted cell" rule from Global Constraints
  - `void Fill(int type, WeatherBase b)`; `IReadOnlyList<(int X,int Y)> Paint(int cx, int cy, int size, int type, WeatherBase b)` (square brush, size 1/3/5, clipped to the grid, returns the changed cells)
  - `void Smooth(IEnumerable<(int X,int Y)> changed, int band = 3)`
  - `static WeatherMap NewFrom(WeatherBase b, int type)` — a whole map of one type, wind from the base map
  - `WeatherMap Clone()`

- [ ] **Step 1: Write failing tests** (use Korea's base maps and `building.twx`)
  - `Fill(1)` on a copy of `building.fmap`: TypeCounts `{1: 3481}`, Pressure 1020, Temperature 21, wind planes unchanged, planes 23–29 equal `Sunny.fmap`→v8 planes;
  - `Paint(10, 10, 3, 4)` returns 9 cells; those cells have type 4;
  - after `Smooth` of that stroke: a cell 2 away from the patch has pressure strictly between 994 and 1013; a cell 5 away is still exactly 1013; types unchanged everywhere;
  - wind direction average: two neighbours at 350° and 10° with equal speed smooth to a direction within 1° of 0°;
  - `Paint(0, 0, 5, 4)` and `Smooth` at the corner raise no exception and produce no NaN in any plane;
  - `WeatherBase.Load` on a temp folder holding only `Sunny.fmap` → `Has(1)` true, `Has(2)` false.
- [ ] **Step 2:** run CoreTest; expected: build error.
- [ ] **Step 3:** implement. Smoothing: for each cell within `band` of any changed cell, new value = weighted mean over the (2·band+1)² neighbourhood with weight `band + 1 − chebyshevDistance`, computed from a snapshot; wind as (u, v) per level, back to speed/direction.
- [ ] **Step 4:** run CoreTest; expected: "weather edit:" lines OK.
- [ ] **Step 5:** commit "Weather map editing: fill, paint, smooth".

### Task 4: Verify the grid placement in BMS (with the user)

**Files:**
- Create: `TerrainTool/tests/CoreTest/WeatherOrient.cs` (a `--weather-orient <campaignDir> <te>` mode of CoreTest)

**Interfaces:**
- Consumes: Tasks 1–3.

- [ ] **Step 1:** implement the mode: copy `<te>.tac/.twx/.fmap` to `wx orient.*` in the given folder, then paint Inclement (size 5) at cell index 0's corner, and Poor (size 3) at grid (x = 40, y = 10); set Map Model with flag 1. Only the user runs it against BMS's Campaign folder, with BMS closed.
- [ ] **Step 2:** ask the user to open `wx orient` in BMS and say where the bad weather shows on the TE's weather map / in flight (which corner; whether the Poor patch is east-south or another quadrant).
- [ ] **Step 3:** if the result differs from "cell 0 = south-west, x = west→east", change only `WeatherMap.Index` and the window's drawing transform (Task 5), add a CoreTest line pinning the found orientation, and record it in the spec's "Grid placement" section. Also record whether flag `0xF8` = 1 kept the painted map (if the weather drifted to other maps over an hour, use 0 and pin that in `WithMapModel`'s callers).
- [ ] **Step 4:** delete `wx orient.*` from BMS (after the user's OK) and commit "Weather grid orientation verified in BMS".

### Task 5: `WeatherWindow` and Save

**Files:**
- Create: `CampaignEditor/src/CampaignEditor/WeatherWindow.cs`
- Modify: `CampaignEditor/src/CampaignEditor/CampaignEditorWindow.cs:162-165` (button `wxB` "TE weather (.fmap)…" in the Theater files menu and its tooltip)
- Modify: `CampaignEditor/src/CampaignEditor/Backups.cs` (record a file that did not exist so Restore deletes it)
- Test: CoreTest "weather save:" for the location logic

**Interfaces:**
- Consumes: Tasks 1–3; `CampaignWorkspace.SearchDirs()`, `.EditsFolder`, `.InstallCopyDir`, `.PhotoDir`, `.Theater.SizeKm`; `PhotoTiles` (as `CampaignMap.BuildOverview`); `BmsInstaller.IsBmsRunning()`; `BackupStore.Save`.
- Produces: `public static class WeatherFiles { static IReadOnlyList<string> SaveTargets(CampaignWorkspace ws, string tacPath); static string? TwxTemplate(CampaignWorkspace ws, string tacPath); }` in `TerrainTool.Core/Campaign/WeatherMap.cs`.

- [ ] **Step 1: Write failing tests** for `WeatherFiles`:
  - a `.tac` in BMS's Korea Campaign folder → targets = that folder only;
  - a project workspace whose `.tac` is in `EditsFolder` and also in `InstallCopyDir` → both folders;
  - `TwxTemplate` for a `.tac` without `.twx` → a `.twx` from the same folder, Map Model ones first; for a folder with none → null.
- [ ] **Step 2:** run CoreTest; expected: build error.
- [ ] **Step 3:** implement `WeatherFiles`, then the window as laid out in the spec ("The window"): TE combo (search dirs, first found wins), saved-state line with the warning when Model ≠ 3, brush radio buttons (disabled with a tooltip when `!WeatherBase.Has`), size 1/3/5, Fill all, Load map… (refuse a different grid size), Smooth borders checkbox (default on), Undo (map clones per stroke), cell inspector (all fields; raw for unidentified ones; edits apply to that cell), status line with changed-cell count, Save into BMS (BMS running → message and stop; `BackupStore.Save` each target file; write `.fmap` in the TE's version or v8 when new; `.twx` = existing or template `.WithMapModel(flag from Task 4)`; re-read and refresh the saved-state line), Close asks to discard unsaved changes.
- [ ] **Step 4:** run CoreTest ("weather save:" OK); build CampaignEditor with `dotnet build src\CampaignEditor\CampaignEditor.csproj -c Release` in `C:\BMS Suite\CampaignEditor` after copying; 0 errors.
- [ ] **Step 5:** open the window in the Campaign Editor on Korea: `building.tac` shows "Deterministic … BMS ignores the map", Fair 3481; paint a patch; Save on a copy TE (not the user's own TE) and check the files re-read as Map Model.
- [ ] **Step 6:** commit "Campaign Editor: TE weather editor".
