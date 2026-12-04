# Campaign export / import (XML, CSV) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Export a campaign's objectives and units to XML or CSV and import them back, changing by ID only the fields the editor can safely edit.

**Architecture:** Core (TerrainTool.Core/Campaign): `CampaignExport` turns a `CampaignDoc` into rows (column → text) and writes them; `CampaignImport` reads a file back, compares it with the document (`ImportPlan`) and applies it through the setters that exist (`UniFile.Set*`, `CampaignDoc.SetOwner/SetFirstOwner/SetLine`, `CampObjective.Priority`), returning one undo. Campaign Editor: `ExportImportWindow` and a toolbar button.

**Tech Stack:** C# / .NET 8, WPF, System.Xml.Linq; tests in `TerrainTool/tests/CoreTest/Program.cs` (top-level script, `fail` counter, `OK`/`FAIL` lines).

**Spec:** `docs/superpowers/specs/2026-12-04-campaign-export-import-design.md`

## Global Constraints

- Edit by ID only: rows missing or new in the file are ignored and listed; nothing is added or deleted.
- Objectives: `Owner` always editable (CampaignDoc.SetOwner also handles campaigns that take objectives from the scenario, via deltas); `FirstOwner`, `Priority` (0–255), `Line` (0 none, 1 front, 2 second, 3 third) only when `d.CanEditObjectives`. Position never imported.
- Units: `Owner`, `X`, `Y` for Brigade, Battalion, TaskForce; `Orders` (0–11), `Division`, `AssignedObjective` for Brigade and Battalion; `Supply`, `Fatigue`, `Morale` (0–100) for Battalion only (`UniFile.SetState` only writes battalions). Squadron, Flight, Package: exported, never changed.
- Valid values: team index present in `d.Teams.Teams` (or < 8 when Teams is null); `0 ≤ X < d.TheaterSizeX`, `0 ≤ Y < d.TheaterSizeY` (skip the check when the size is 0); `AssignedObjective` empty/`0:0` or an existing objective Id.
- IDs are written as `VuId.ToString()` = `creator:num`.
- CSV: comma separator, invariant culture, UTF-8 with BOM, RFC 4180 quoting; import accepts `,` or `;` (decided by which appears in the header line).
- XML: root `<Objectives>` or `<Units>` with attributes `file` (file name) and `version` (d.Version); one `<Objective>`/`<Unit>` per row; one child element per column, in column order; a leading comment naming the editable columns.
- One Undo for a whole import; nothing written to disk until the user saves the campaign.

## Review Focus

- A CSV saved by Excel in an Italian locale (`;` separator, values quoted only where needed) must import the same as the comma file. → test in Task 2.
- A file of the other table (units file picked for objectives) must be refused with a clear message, not half-applied. → test in Task 2.
- One invalid value in a row (team 99) must skip only that field; the other fields of the row and other rows still apply. → test in Task 2.
- Re-importing the untouched export must report 0 changes (numbers written and read back identically, no culture drift). → test in Task 2.
- A campaign whose objectives come from the scenario: Owner applies, FirstOwner/Priority/Line are listed as skipped. → test in Task 2 when such a file is available (TE `.tac`), else covered by the rule check in `Plan`.

---

### Task 1: Export (Core)

**Files:**
- Create: `TerrainTool/src/TerrainTool.Core/Campaign/CampaignExport.cs`
- Test: `TerrainTool/tests/CoreTest/Program.cs` (new block before the Korea TvT block)

**Interfaces:**
- Produces:
  - `public enum ExportTable { Objectives, Units }`, `public enum ExportFormat { Xml, Csv }`
  - `public static class CampaignExport`
    - `public static IReadOnlyList<string> Columns(ExportTable t)` — Objectives: `Id, CampId, Type, TypeName, Name, X, Y, Parent, Links, Owner, FirstOwner, Priority, Line`; Units: `Id, Kind, Type, TypeName, NameId, Parent, Elements, Squadron, Airbase, Mission, Owner, X, Y, Orders, Division, AssignedObjective, Supply, Fatigue, Morale`
    - `public static IReadOnlySet<string> Editable(ExportTable t)` — Objectives: `Owner, FirstOwner, Priority, Line`; Units: `Owner, X, Y, Orders, Division, AssignedObjective, Supply, Fatigue, Morale`
    - `public static List<Dictionary<string, string>> Rows(CampaignDoc d, CampaignDb db, ExportTable t)`
    - `public static void Write(string path, CampaignDoc d, CampaignDb db, ExportTable t, ExportFormat f)`
- Values: `Type` = file type − 100 (CT index); objective `TypeName` = `CampaignValidator.TypeName(db.ObjectiveType(o.Type))`; unit `TypeName` = `db.UnitTypeName(u.Type)`; `Kind` = `u.Kind.ToString()`; `Links` = link target Ids joined by a space; `Elements` = Ids joined by a space; `Mission` = `u.MissionName` for flights, empty otherwise; `Line` = `o.Line`; `Name` = `o.Name`; ids that are null (`IsNull`) are written empty. Fields that don't apply to a kind are empty.

- [ ] **Step 1: Write the failing test** — load `C:\Falcon BMS 4.38\Data\Campaign\Save0.cam` with `CampaignDb.Load(new[] { bmsObjects })` (skip with a "not installed" line when missing); export both tables in both formats to a temp folder; assert:
  - `Rows(...Objectives).Count == d.Objectives.Count` and `Rows(...Units).Count == d.Units.Units.Count`
  - the CSV header line equals `string.Join(",", Columns(t))`
  - the XML root name is `Objectives` / `Units` and has as many child elements as rows
  - test names: `export: objectives rows`, `export: units rows`, `export: csv header`, `export: xml rows`
- [ ] **Step 2: Run** `dotnet run --project TerrainTool/tests/CoreTest/CoreTest.csproj -c Release` — expected: build error, `CampaignExport` not defined.
- [ ] **Step 3: Implement** `CampaignExport` as above (XML with `XDocument`, CSV by hand with quoting of `"`, `,`, `;`, newlines).
- [ ] **Step 4: Run** the tests — expected: the four `export:` lines `OK`, `ALL TESTS OK`.
- [ ] **Step 5: Commit** `Campaign Editor export (Core): objectives and units to XML / CSV`.

### Task 2: Import (Core)

**Files:**
- Create: `TerrainTool/src/TerrainTool.Core/Campaign/CampaignImport.cs`
- Test: `TerrainTool/tests/CoreTest/Program.cs` (after the Task 1 block)

**Interfaces:**
- Consumes: `ExportTable`, `CampaignExport.Columns/Editable/Rows/Write`.
- Produces:
  - `public sealed record ImportChange(VuId Id, string Field, string Old, string New)`
  - `public sealed class ImportPlan { public ExportTable Table; public List<ImportChange> Changes = new(); public List<string> Skipped = new(); public List<string> Summary(); }` — `Summary()`: one line per field with its count, then up to 20 change lines `Id Field: old → new`, then the skipped lines.
  - `public static class CampaignImport`
    - `public static (ExportTable Table, List<Dictionary<string, string>> Rows) Read(string path)` — `.xml` by root name; `.csv` by header (contains `Kind` → Units, contains `Priority` → Objectives, else `InvalidDataException`).
    - `public static ImportPlan Plan(CampaignDoc d, ExportTable expected, string path)` — throws `InvalidDataException("This is a units file, not an objectives file")` (and the reverse) when the table read is not `expected`.
    - `public static Action Apply(CampaignDoc d, ImportPlan p)` — applies every change, sets `d.Dirty`, returns one undo that puts the old values back.
- Skipped line texts: `unknown Id {id}`, `{id} {field}: '{value}' is not a team`, `{id} {field}: '{value}' is outside the map`, `{id} {field}: '{value}' is not an objective`, `{id} {field}: '{value}' is not a number between {a} and {b}`, `{id} {field}: not editable for a {kind}`, `{id} {field}: the objectives come from the scenario (only Owner can change)`, and one line `{n} objectives/units of the campaign are not in the file` when n > 0. A cell that is empty or equal to the current value is no change and no skip.

- [ ] **Step 1: Write the failing tests** (same Save0.cam, guarded the same way):
  - `import: untouched export gives 0 changes` — for both tables and both formats: `Plan(d, t, file).Changes.Count == 0 && Skipped.Count == 0`.
  - `import: csv changes apply` — export units CSV, change one battalion's `Orders`, `Morale`, `X` and one brigade's `Owner` to another existing team; write the file back with `;` separators; `Plan` gives exactly 4 changes; `Apply`; the four values on `d.Units` equal the new ones.
  - `import: invalid values skipped` — in the same file one battalion `Owner` = `99` and its `Division` changed: plan has the Division change and a skip line containing `is not a team`.
  - `import: unknown id listed` — a row with Id `9:999999` → skip line `unknown Id 9:999999`.
  - `import: wrong table refused` — `Plan(d, ExportTable.Objectives, unitsFile)` throws `InvalidDataException`.
  - `import: undo restores` — after `Apply`, calling the returned undo puts the four original values back.
  - `import: saved and reloaded` — apply the objectives XML with one `Priority` change (only if `d.CanEditObjectives`), `d.Save(temp)`, reload with `CampaignDoc.Load`, value is the new one.
- [ ] **Step 2: Run** CoreTest — expected: build error, `CampaignImport` not defined.
- [ ] **Step 3: Implement** `CampaignImport` with the rules in Global Constraints; numbers parsed with `CultureInfo.InvariantCulture`; Ids parsed `creator:num`.
- [ ] **Step 4: Run** CoreTest — expected: all `import:` lines `OK`, `ALL TESTS OK`.
- [ ] **Step 5: Commit** `Campaign Editor import (Core): by Id, only editable fields, preview plan, one undo`.

### Task 3: Window and button (Campaign Editor)

**Files:**
- Create: `CampaignEditor/src/CampaignEditor/ExportImportWindow.cs`
- Modify: `CampaignEditor/src/CampaignEditor/CampaignEditorWindow.cs` (toolbar next to "Start time…", and an `OpenExportImport()` like `OpenTrim()` at line ~600)

**Interfaces:**
- Consumes: `CampaignExport.Write`, `CampaignImport.Plan/Apply`, `ImportPlan.Summary`.
- Produces: `public sealed class ExportImportWindow : Window` with `public ExportImportWindow(CampaignDoc d, CampaignDb db)` and `public event Action<Action, string>? Applied;` (undo, summary), as `TrimUnitsWindow`.

- [ ] **Step 1: Build the window** — radio buttons Objectives / Units, XML / CSV; **Export…** (SaveFileDialog, default name `<campaign>_objectives.csv` etc.); **Import…** (OpenFileDialog, `.xml;.csv`) → preview TextBox (Consolas, `Summary()`), **Apply** enabled when `Changes.Count > 0`; a gray line listing the editable fields of the chosen table; errors from `Plan` shown in the preview, not as a crash. Title `Export / import – <file>`.
- [ ] **Step 2: Toolbar button** `Export / import…` (tooltip: objectives and units to XML or CSV, import changes back by Id) → `OpenExportImport()`: pushes `() => { undo(); FillUnits(); _map.InvalidateVisual(); RefreshProps(); }` onto `_undo` and marks dirty, as `OpenTrim()`.
- [ ] **Step 3: Build** `dotnet build CampaignEditor/src/CampaignEditor/CampaignEditor.csproj -c Release` — expected `Errori: 0`.
- [ ] **Step 4: Check in the app** — open Save0.cam of Korea KTO, export units CSV, change one battalion's Orders in the file, import: preview shows 1 change, Apply, the unit's Orders in the editor changed, Ctrl+Z puts it back.
- [ ] **Step 5: Commit** `Campaign Editor: Export / import… window (objectives and units, XML or CSV)`, copy changed files to `C:\BMS Suite` (CRLF).
