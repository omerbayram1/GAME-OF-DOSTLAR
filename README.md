# GameOfDOSTLAR

Windows companion for monitoring system resources and choosing manual,
hardware-aware GameLoop 7.1 / PUBG Mobile settings. When GameLoop is running,
the app checks its connected Android emulator via the bundled GameLoop ADB
client discovered from the running processes and registered install paths.
It also checks versioned `Application` folders under GameLoop's install path.
The ADB search recognizes the Windows uninstall entry for TenStore Android
Connect, but that does not establish compatibility with its Android engine.
It reads the Android package list on connected virtual devices and automatically
retries detection every 15 seconds. If ADB is unavailable, it also checks
GameLoop's registered installation paths and game-icon cache, labeling cache
matches as unverified. ADB diagnostics are shown when no device or package is
found. When GameLoop is
closed, it checks Windows uninstall records and GameLoop's cached game icons;
cached-icon detections are labeled as potentially stale.
At startup, it also searches known GameLoop registry and install locations for
configuration candidates, reporting setting names without displaying stored
values. It also checks the GameLoop 7 `Configs.db` database read-only for
PUBG display configuration fields, without displaying their stored values.
Its PUBG profile page offers selectable emulator resolutions (including
4:3 tablet sizes), DPI, graphics quality, and FPS targets. Applying these
selections directly to PUBG is not yet supported. After confirmation, the PUBG
launch button requests launch, waits up to 60 seconds for the virtual Android,
and collects a local read-only report. If the PUBG process is observed, it then
backs up and applies the selected Android display size and DPI. It does not set
the game's graphics or FPS. Users can create
and select multiple timestamped backups of six legacy GameLoop registry values.
Restoring a backup explicitly changes those GameLoop values; it first saves the current
values and attempts rollback if restoration fails. Backups cover these six
settings only, not the entire emulator or game.

The Android display buttons apply the selected size and DPI to a single
detected virtual Android containing PUBG Global through GameLoop's ADB. This
changes the Android display for all apps and can persist; it does not set
in-game graphics or FPS or guarantee PUBG's internal rendering resolution.
After confirmation, the app saves a backup under
`%LOCALAPPDATA%\PUBGPerformanceToolkit\AndroidDisplayBackups` and checks the
result. Select that backup using the restore button to undo the overrides.
The emulator must be running and ADB must be available.

The registry mappings and game launch arguments may behave differently in
different GameLoop builds, including beta releases. A successful registry
readback verifies only stored values, not that GameLoop or PUBG applied them.
Check the settings and game launch manually. FPS targets can be clamped or
ignored and do not guarantee the in-game frame rate.

The 30-second system benchmark records CPU and RAM samples in CSV files under
`%LOCALAPPDATA%\PUBGPerformanceToolkit\Benchmarks`. It does not measure game
FPS, GPU utilization, temperatures, or frame times. GameLoop backups are kept
under `%LOCALAPPDATA%\PUBGPerformanceToolkit\GameLoopBackups`.

The offline performance assistant updates automatically using the latest 30
CPU and RAM samples and reports whether a GameLoop process was detected. It
does not measure PUBG FPS, GPU utilization, or temperatures and does not send
its samples anywhere. The separate update checker still uses the internet.

The keymap window opens exported GameLoop `KeyMapFileData` XML files and can
back up the original or save an edited copy. It edits only simple A-Z and 0-9
key mappings; mouse, special-key and advanced mappings remain unchanged. The
copy is not automatically imported into GameLoop.

The PUBG save inspector reads a selected file and reports only whether known
field names occur as UTF-8 or UTF-16 text. It does not expose values, modify the
file, verify that it is the active save, or establish how settings are encoded.

The optional Windows High Performance power plan can increase power consumption
and heat without improving FPS. It is only activated if already available and
after confirmation. The previous active plan is saved in
`%LOCALAPPDATA%\PUBGPerformanceToolkit\power-plan-backup.txt` and can be
restored from the app. No plan is created or deleted.

Optionally, choose a logical processor count for GameLoop processes in the
GameLoop status panel. After confirmation, the app selects the first available
logical processors from each process's original affinity and saves the choice.
Only processes under detected GameLoop install paths are changed. While
GameOfDOSTLAR is running, the selection is reapplied to new processes.
Turning the option off stops future changes; existing processes keep their
current affinity until restarted. Restart GameLoop before increasing the count
if the original affinity is no longer available after restarting GameOfDOSTLAR.
Multiple Windows processor groups are not supported. Logical processors may
share physical cores, and choosing a count does not guarantee faster performance.

The launcher is detected from GameLoop's registered installation paths.
Current installations using `GameLoop.exe` are supported alongside older
`AppMarket.exe` builds; if automatic detection fails, select the GameLoop
executable manually.

The PUBG launch button locates `GameLoopLauncher.exe` or `AppMarket.exe` and
requests PUBG Mobile Global (`com.tencent.ig`); mappings for the game's own
settings are not yet verified. After launch it records the selected targets,
PUBG package version when readable, three Android display/process samples and
the current CPU/RAM summary under `%LOCALAPPDATA%\PUBGPerformanceToolkit\PubgDiagnostics`.
actual in-game graphics, FPS, GPU utilization and temperatures are not measured.
After collecting the report, display changes affect all Android apps and may
persist. If PUBG is not observed, display settings are not applied. If Android
cannot be detected, a status report records the failure. The
diagnostic does not write to the GameLoop database. GameLoop build
compatibility and in-game limits may vary.

## Download and run

Download the Windows x64 ZIP from the repository's Releases page, extract both
executables into the same folder, then run `GameOfDOSTLAR.exe`.
Keep `GameOfDOSTLAR.Updater.exe` beside the app so future updates can be installed.
The self-contained build includes the .NET runtime; no separate runtime
installation is needed.

The [download and release page](https://omerbayram1.github.io/GAME-OF-DOSTLAR/)
is published from `docs/` through GitHub Pages and shows the latest repository
release dynamically.

## Updates

The app checks the latest GitHub release at startup and every four hours.
To publish a release, push a semantic-version tag such as `v1.0.1`. The
Windows workflow builds the app and updater, creates a ZIP, generates a
SHA-256 manifest, and publishes both files as release assets.
When an update is available, its download size is shown; the download UI
reports live percentage and downloaded/total MiB before SHA-256 verification.

The updater downloads only from this repository's GitHub release, verifies the
package digest, keeps a backup of replaced executables, and asks before
installing. The repository must be public for unauthenticated update checks.
Do not put access tokens or signing keys in the app or source repository.

## Build locally

```powershell
dotnet publish PUBG-Performance-Toolkit.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
dotnet publish Updater/PUBG-Performance-Toolkit.Updater.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
dotnet run --project tests/Checks/Checks.csproj -c Release
```

The app does not modify PUBG files. GameLoop settings and the Windows power
plan change only when the user confirms an action or restores a backup.
