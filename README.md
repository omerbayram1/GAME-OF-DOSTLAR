# GameOfDOSTLAR

Windows companion for monitoring system resources and choosing manual,
hardware-aware GameLoop 7.1 / PUBG Mobile settings. When GameLoop is running,
the app checks its connected Android emulator via the bundled GameLoop ADB
client and reports recognized PUBG Mobile installations. When GameLoop is
closed, it checks Windows uninstall records and GameLoop's cached game icons;
cached-icon detections are labeled as potentially stale.
At startup, it also searches known GameLoop registry and install locations for
configuration candidates, reporting setting names without displaying stored
values. Its PUBG profile page offers selectable emulator resolutions (including
4:3 tablet sizes), DPI, graphics quality, and FPS targets. Applying a profile
requires GameLoop to be closed; the app backs up the previous DWORD registry
values, writes and verifies the selected values, and provides a restore action.
FPS targets can be clamped or ignored by GameLoop or the game and do not
guarantee the in-game frame rate. The app does not modify PUBG files or
anti-cheat components.

The launcher is detected from GameLoop's registered installation paths.
Current installations using `GameLoop.exe` are supported alongside older
`AppMarket.exe` builds; if automatic detection fails, select the GameLoop
executable manually.

## Download and run

Download the Windows x64 ZIP from the repository's Releases page, extract both
executables into the same folder, then run `GameOfDOSTLAR.exe`.
Keep `GameOfDOSTLAR.Updater.exe` beside the app so future updates can be installed.
The self-contained build includes the .NET runtime; no separate runtime
installation is needed.

## Updates

The app checks the latest GitHub release at startup and every four hours.
To publish a release, push a semantic-version tag such as `v1.0.1`. The
Windows workflow builds the app and updater, creates a ZIP, generates a
SHA-256 manifest, and publishes both files as release assets.

The updater downloads only from this repository's GitHub release, verifies the
package digest, keeps a backup of replaced executables, and asks before
installing. The repository must be public for unauthenticated update checks.
Do not put access tokens or signing keys in the app or source repository.

## Build locally

```powershell
dotnet publish PUBG-Performance-Toolkit.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
dotnet publish Updater/PUBG-Performance-Toolkit.Updater.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

The app does not modify PUBG files or GameLoop settings automatically.
