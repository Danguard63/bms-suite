# BMS Suite

<a href="https://ko-fi.com/danguard63"><img src="https://storage.ko-fi.com/cdn/kofi2.png?v=3" height="48" alt="Support me on Ko-fi"></a>

**The BMS Suite is free.** If it saves you time, you can [buy me a coffee on Ko-fi](https://ko-fi.com/danguard63) ☕ – every coffee helps new tools and updates.

Editing tools for **Falcon BMS 4.38**: theaters, objectives, campaigns, user interface art, 3D models and databases.
One main menu (`BMSSuite.exe`) starts every program on the theater you are working on.

| Program | What it does |
|---|---|
| **TerrainTool** | Builds the New Terrain of a theater from free real-world data (elevation, water, land cover, roads), the input for Terrain Builder. |
| **Objective Studio** | Objectives of a theater: airbases and layouts, pieces, parking, bridges, coastal moves; builds and installs the objects with a backup. |
| **Art Editor** | User interface art: flags, menu backgrounds, banners, campaign pictures, small maps, patches, fonts, sounds, texts. |
| **Campaign Editor** | Campaigns (.cam) and Tactical Engagements (.tac): units, squadrons, objectives, priorities, stations, theater cells. |
| **Model Editor** | 3D models: DirectX view with PBR materials, DOFs, switches, slots, Parent.dat checks; textures; the theater's database, with Duplicate for a copy of an aircraft under another name (PvP sides). |
| **Database Interchange** | Copies bases and objective layouts, aircraft, helicopters, vehicles, ships, weapons and unit types from one theater to another, renumbered for the destination; choice for same-name records (add, replace, keep) and optional copy of the Sim files they need. |
| **4.37 Units Converter** | Aircraft, helicopters, vehicles and weapons of an old BMS database into a 4.38 theater: models, hardpoints, weapons, squadrons, TE list, names, own flight model for AI-only aircraft; backup and restore. |
| **Sim Editor** | A theater's own Sim files (missiles, radars, vehicles, AI-only aircraft), database changes and SAM check, for any add-on theater or TerrainTool project; install with backup and restore. |

## Download and install

1. Open **Releases** (right side of this page) and download `BMSSuite-<version>.zip`.
2. Unzip it into a folder you can write to, for example `C:\BMS Suite` (not inside `Program Files`, not inside BMS).
3. Start `BMSSuite.exe`.

If Windows says it cannot open a program or that it may be unsafe, right-click the zip → Properties → **Unblock** before
unzipping it (or run `Get-ChildItem -Recurse | Unblock-File` in the BMS Suite folder). See also the code signing policy below.

Needs Windows 10/11 x64 and the **.NET 8 Desktop Runtime** (free, from Microsoft:
https://dotnet.microsoft.com/download/dotnet/8.0 → ".NET Desktop Runtime" x64). Windows asks to install it the first time if it is missing.

## User guide

[BMS-Suite-User-Guide.pdf](docs/BMS-Suite-User-Guide.pdf) – every program with screenshots, typical workflows and troubleshooting. It is also inside the release zip.

## Safety

- The programs read Falcon BMS. Before a program writes into BMS it copies every file it replaces into its own backup folder,
  and each program has a **Restore**. The main menu lists every backup.
- Close BMS before installing anything into it. **Back up your BMS `Data` folder** before you start editing.
- The Korea art (`Data\Art`) and the shared objects (`Data\Terrdata\objects`) of BMS are never changed.

## Code signing policy

The release programs are signed: free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by
[SignPath Foundation](https://signpath.org/). What is signed, who approves each release and the privacy policy:
[docs/CODE_SIGNING.md](docs/CODE_SIGNING.md).

## Build from source

Needs the .NET 8 SDK on Windows.

- One program: run `build.bat` in its folder, then `run.bat`.
- The whole package: `powershell -ExecutionPolicy Bypass -File tools\make-release.ps1 -Version 0.1.0` → `dist\BMSSuite-0.1.0.zip`.
- GitHub Actions builds the package on every push to `main` (run → Artifacts); publishing a release `vX.Y.Z` on GitHub builds the zip and attaches it.

The shared library is `TerrainTool\src\TerrainTool.Core`; every program references it.

## License

Copyright (C) 2026 Danguard63.

The BMS Suite is free software: you can redistribute it and/or modify it under the terms of the **GNU General Public License version 3** ([LICENSE](LICENSE)). It comes with no warranty. If you distribute a modified version, its source code must be published under the same license. Third-party code and data keep their own licenses: see [CREDITS.md](CREDITS.md).

The BMS Suite is free. If it helps you, you can buy me a coffee on [Ko-fi](https://ko-fi.com/danguard63) – thank you!

<a href="https://ko-fi.com/danguard63"><img src="https://storage.ko-fi.com/cdn/kofi2.png?v=3" height="48" alt="Support me on Ko-fi"></a>

Falcon BMS is a product of Benchmark Sims. This project is not affiliated with Benchmark Sims. Third-party data and code: see [CREDITS.md](CREDITS.md).
