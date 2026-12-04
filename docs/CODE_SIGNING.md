# Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

The programs of the BMS Suite release package are signed so that Windows (SmartScreen, Smart App Control, antivirus
reputation checks) can tell they come from this repository and have not been changed since they were built.

## What is signed

Only the BMS Suite's own programs and libraries, built from this repository by GitHub Actions
([release workflow](../.github/workflows/release.yml)) when a release is published:

- `BMSSuite.exe` (the main menu)
- in `Programs\<program>\`: `ArtEditor`, `CampaignEditor`, `DatabaseInterchange`, `ModelEditor`, `ObjectiveStudio`,
  `SimEditor`, `TerrainTool`, `UnitsConverter` (`.exe` and `.dll`), `TerrainTool.Core.dll`, `TerrainTool.Gis.dll`

The third-party libraries shipped with them (GDAL and its libraries, HelixToolkit, SharpDX, NVorbis, SpeexSharp,
Microsoft runtime files; see [CREDITS.md](../CREDITS.md)) are open source or Microsoft redistributables and are included
as they are, not signed with this certificate. The Microsoft files (Visual C++ runtime, and `msodbcsql17.dll`, the
Microsoft ODBC Driver 17 that the GDAL build of the MaxRev.Gdal package links to) come with that package and are
already signed by Microsoft.

Every signing request is approved by hand. The list of files and the build settings SignPath checks are in
[docs/signpath/artifact-configuration.xml](signpath/artifact-configuration.xml).

## Team roles

The BMS Suite has one maintainer, who holds all three roles:

- Committers and reviewers: [Danguard63](https://github.com/Danguard63) (owner of the repository; changes proposed by
  anyone else, e.g. pull requests, are reviewed by him before they are merged)
- Approvers: [Danguard63](https://github.com/Danguard63)

Multi-factor authentication is required on GitHub and on SignPath for every team member.

## Privacy policy

This program will not transfer any information to other networked systems unless specifically requested by the user or
the person installing or operating it.

The BMS Suite has no telemetry, no accounts and no automatic update check. It connects to the Internet only when you start
a step that needs public data, and then only to download that data: elevation, land cover, forest, water and satellite
imagery for the Terrain Tool (Copernicus DEM, ESA WorldCover, GEBCO, Hansen Global Forest Change, EOX Sentinel-2 cloudless,
OpenStreetMap through Geofabrik, osmdata.openstreetmap.de and Overpass API servers, GeoNames, OurAirports). Those
services have their own terms and privacy policies. Links in the programs (user guide, satellite view of a place, the
Ko-fi page) open in your browser only when you click them.

## Changes to your system

The BMS Suite does not install itself and changes no Windows settings. Its programs write into your Falcon BMS folder only
when you ask them to (Install buttons), and they back up every file they replace first: main menu → Backups, and Restore
in the program that made the change.

## Uninstalling

Restore the changes you no longer want (main menu → Backups), then delete the BMS Suite folder. Nothing else is left on
your computer.
