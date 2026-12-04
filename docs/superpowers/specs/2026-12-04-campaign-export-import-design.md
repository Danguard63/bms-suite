# Campaign Editor: export / import of objectives and units (XML and CSV)

## Why

cougar56th asked on the forum (thread 33954, post 467043) to export a campaign's objectives and units to XML and import
them back; Hardy BMS said CSV is fine too. The trimming he wanted it for is now done by "Trim ground units", so the
export/import is for looking at a campaign in a spreadsheet or another tool and changing values in bulk. It ships in the
next release together with the Interchange fixes and code signing.

## Goals

- Export the objectives and the units of the open campaign or TE file, one file each, as XML or CSV, with every field
  the editor reads (also the read-only ones, so the file is useful to look at).
- Import a file back: change, by ID, only the fields the editor can safely edit; preview first; one Undo for all.

## Non-goals

- Adding or deleting objectives or units through the file (risk of broken links: brigade ↔ battalions, flights,
  packages). Rows that are missing or new in the file are ignored and listed in the preview.
- Moving objectives (that belongs to the Objective Studio), changing unit types, flights' and packages' routes.

## Approach (picked: A)

- **A. Edit by ID only** (picked). Safe, small, uses the setters the editor already has (`UniFile.SetOwner/SetPosition/
  SetOrders/SetDivision/SetAssignedObjective/SetState`, `CampaignDoc.SetOwner/SetFirstOwner/SetLine`, `Priority`).
- B. Also add / delete rows: much more work and the broken-link risk the forum reply warned about. Rejected.

## Design

**Where:** an "Export / import…" button in the Campaign Editor toolbar (next to "Start time…"), opening a small window:
Objectives or Units, XML or CSV, **Export…** (save dialog) and **Import…** (open dialog → preview → Apply).

**Objectives** (one row per objective):
- read-only: `Id` (creator:num), `CampId`, `Type` (CT), `TypeName`, `Name`, `X`, `Y` (km grid), `Parent`, `Links`
- editable: `Owner`, `FirstOwner` (team numbers), `Priority` (0–255), `Line` (0 none, 1 front, 2 second, 3 third)
- editable only if the file has its own objectives (`CanEditObjectives`); otherwise the import says so and skips them.

**Units** (one row per unit):
- read-only: `Id`, `Kind`, `Type` (CT), `TypeName`, `Name`, `Parent`, `Elements`, `Squadron`, `Airbase`, `Mission`
- editable for brigades, battalions and task forces: `Owner`, `X`, `Y`; for brigades and battalions also `Orders`
  (0–11), `Division`, `AssignedObjective` (objective Id), `Supply`, `Fatigue`, `Morale` (0–100)
- squadrons, flights and packages: exported, never changed by an import.

**Formats:**
- XML: `<Objectives>` / `<Units>` root with the campaign file name and version as attributes, one `<Objective>` /
  `<Unit>` element per row, one child element per field (as BMS's own XML tables); a comment lists the editable fields.
- CSV: header row with the same field names, comma separator, invariant culture (dot decimals), UTF-8 with BOM so
  Excel opens it; quoted text where needed. Import also accepts `;` (Excel in Italian/European locale saves it).

**Import rules:**
- Rows matched by `Id`; unknown Ids and rows of the other file type are listed, not applied.
- A value is applied only when it differs and is valid (existing team, position inside the map, existing objective,
  range); invalid values are listed with the reason and skipped, the rest still applies.
- Preview: count of changes per field, the first lines of each change, the skipped rows; Apply = one Undo entry.
- Nothing is written to disk until the user saves the campaign, as for every other edit.

## Left to the builder

Layout of the window, the exact preview text, the Core class split (e.g. `CampaignExport` in TerrainTool.Core,
window in CampaignEditor), CoreTest round-trip tests (export → change some fields → import → check, plus invalid rows).
