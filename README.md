# GameLoop Performance

A Windows WPF utility for monitoring system load, inspecting GameLoop-related settings, and launching GameLoop with reversible Windows performance preferences.

## Features

- Flame-red dark dashboard with navigation for performance, inventory and user settings backups.
- Named launch profiles persist power-plan, GPU preference, resolution, NVIDIA DRS, high-priority and launch-path selections for quick reuse.
- The display and graphics page now connects the supplied GLSuite Core APIs for renderer mode, Frame Generation, PUBG lobby/match FPS and quality, and resolution/FPS display writes. Changes require GameLoop to be stopped and create GLSuite snapshots under the local application backup folder. CPU temperature, renderer and frame generation reads are shown with explicit errors; real hardware validation remains required.
- Appearance settings support ember, navy and ocean themes plus a compact navigation layout.
- The home dashboard keeps a local, bounded CPU and memory history for the latest samples.
- The recording page captures a selectable monitor or window to AVI/MJPEG, supports 720p/1080p/original quality and 15/30 FPS, and mixes adjustable system-audio and microphone levels.
- Windows releases run one UI executable built from this repository's source: `GameLoopPerformance.exe`. The separate uploaded `GLPerfomanceSuite.exe`, its UI assembly and runtime config are excluded from the app and installer. The integrated app checks for an already-running standalone suite and blocks settings writes until it is closed. Only the GLSuite Core/Contracts APIs and required OpenGL/Guard/FrameGen helper runtimes are included. Use **GLSuite bileşenlerini kur** only for those helper components; their EXEs are non-UI helpers. Existing standalone suite copies are not automatically deleted from user PCs. The original ZIP and captured installation-state JSON are retained as bundled reference artifacts but are never extracted or applied as live state. The PawnIO installer is copied but never started automatically. The installer excludes .NET diagnostic DAC files from the installed runtime because the supplied runtime pack has known security advisories; their originals remain in the uploaded-artifact folder. Guard and FrameGen have not been runtime-tested on Windows.
- Shows live system CPU and memory usage.
- On first launch, scans all known GameLoop install, user-data and temporary directories for file metadata, configuration/save-file candidates, GameLoop executable version resources, and the largest files. It does not open configuration/save contents, skips reparse points, excludes the shared Tencent beacon/androws telemetry directory, and limits scans to three minutes/one million files. The local JSON report contains root-relative paths and can be exported for the user to review and manually share; the app does not upload scan data.
- Inventories the GameLoop paths, shortcuts, registry keys, service, firewall application paths, installed GameLoop executables, GPU preferences, Vulkan/OpenGL loader files, display adapters, and the current hardware-accelerated GPU scheduling value.
- Read-only system diagnostics report the Windows version, WMI-reported current adapter display modes, CPU firmware virtualization and hypervisor status, optional virtualization features, VBS, memory integrity, and the `GLABoxSup` driver service record. Some checks require Windows components or elevated access; errors and unavailable data are reported rather than treated as disabled. A service record does not establish that the driver is healthy, and a WMI display mode is not the monitor's maximum refresh rate.
- Selects an installed Windows power plan, enables Windows Game Mode, and applies the selected Windows GPU preference (high performance, default, or power saving) to detected GameLoop executables before launch.
- Offers preset or custom GameLoop render dimensions and DPI by saving to the current user's `Software\Tencent\MobileGamePC` values `VMResWidth`, `VMResHeight`, and `VMDPI`. The original registry values are journaled before changes and restored on app close or next startup. GameLoop must be closed for the new values to take effect; whether a particular GameLoop version accepts a preset is not guaranteed. The 4K preset is explicitly version/hardware dependent.
- Defaults the GameLoop display preset to 1920 x 1440 (4:3), while allowing the user to choose another preset or custom dimensions.
- By default, uses NVIDIA's installed NVAPI/DRS driver API to apply user-selected texture quality and VSync settings to existing per-application profiles for `GameLoop.exe`, `GameLoopVm.exe`, and `GLABoxHeadless.exe`. Original profile-local values are journaled and restored on close or next startup. An NVIDIA driver and existing matching application profiles are required; it does not create profiles or modify global settings. Vulkan/OpenGL runtime presence and "Present layered" status are not renderer controls, and the utility does not inject Vulkan layers or DLLs into the game.
- Optionally monitors detected GameLoop processes and sets high process priority only when they have loaded an `opengl32.dll` or `vulkan-1.dll` from a detected GameLoop executable directory. It can monitor an already-running instance or start after launch. This does not select or force a graphics backend; a loaded library alone does not prove which renderer is active. The interface reports matches and access errors. Elevated GameLoop processes may require the utility to run elevated. High priority can slow other applications.
- Optionally limits detected GameLoop processes to a selected number of available logical processors. The selection is saved with the launch profile, applied only to executable paths discovered under GameLoop install folders, and restored on app close or next startup. Windows' default processor assignment remains unchanged unless a count is selected. Processor groups and counts unavailable to a process are reported as unsupported.
- Before changing a process priority, saves its original value, PID, start time, and executable path in `%LocalAppData%\GameLoopPerformance\process-priority-state.json`. It restores live matching processes on close or on the next launch after a crash; processes that exited or whose PID was reused are not modified. A per-user application lock prevents concurrent utility instances from conflicting.
- Starts the selected GameLoop application executable through the Windows shell so Windows can request elevation when required. Approve the UAC prompt with the current Windows account; per-user GPU settings may not apply if a different account is used.
- Alternatively displays the icon and opens a user-selected Windows `.lnk` shortcut created by GameLoop for PUBG Mobile Beta, after applying the selected Windows settings. The shortcut path is saved in `%LocalAppData%\GameLoopPerformance\game-shortcut.txt`. The user must select the correct Beta shortcut; the utility cannot verify that the shortcut starts the game. GameLoop's emulator is still required, and the shortcut may open its window. Windows shell acceptance is not proof the game started.
- Saves original power-plan and registry values before changing them. The app restores them on normal close and attempts recovery at its next start if the previous session did not close cleanly.
- Previews and, after confirmation, removes only GameLoop-related temporary files older than seven days. It does not delete install files, game assets, or user settings.
- The shared `%AppData%\Tencent\beacon\androws` telemetry directory is inventoried as protected and is deliberately excluded from temporary-file cleanup.
- Backs up/restores allowlisted user configuration files with SHA-256 integrity checks and a safety backup before overwrite. A GameLoop version mismatch is shown before restore.
- Detects OpenGL/Vulkan runtime and driver registration. It does not copy DLLs into GameLoop or Windows folders; those components must come from official GPU drivers. Windows cannot safely force GameLoop's Android rendering backend externally, so select OpenGL/Vulkan through GameLoop's supported settings. Hardware-accelerated GPU scheduling is read-only because changing it may require rebooting and supported hardware.
- The app does not force OpenGL/Vulkan or alter PUBG's match/lobby quality/FPS in its `Active.sav`; supported renderer and in-game settings are version-dependent and require a verified backup and setting map. Key mapping and WASD speed remain GameLoop-managed. Windows GPU preference records do not prove which GPU the game actually uses.
- Registry keys other than the session's GPU/Game Mode preferences, GameLoopService, and firewall rules remain read-only; the utility does not disable services or open firewall ports.

Configuration backups are stored in `%LocalAppData%\GameLoopPerformance\Backups`. Only `.cfg`, `.conf`, `.ini`, `.json`, `.properties`, and `.xml` files under the current user's GameLoop/Androws roaming folders are included. Limits are 64 MiB per file and 1 GiB per backup.

## In-app updates

The app automatically checks public releases in `omerbayram1/GAME-OF-DOSTLAR` at startup without a GitHub token. Only published, non-prerelease tags named `gameloop-performance-v<major>.<minor>.<patch>` are considered. When an update is available, the app asks before downloading and installing. A new release must include a `GameLoopPerformance-v<version>-win-x64.zip` asset with GitHub's SHA-256 digest. The archive may contain the complete multi-file publish folder and must include `GameLoopPerformance.exe`; paths must stay inside the package. The application verifies the archive, replaces published files in its own folder, restarts, and leaves the package in the temporary directory until the OS cleanup cycle. The digest checks transfer integrity; it is not a publisher signature.

Extract the app to a user-writable folder before updating. Updating from a protected folder such as `Program Files` may fail due to permissions. Versions before 0.1.4 must be downloaded and installed manually once because they use the previous private repository. Version 0.1.7 also needs one manual update to 0.1.8: its updater only accepts a single-file ZIP, while 0.1.8 ships the full folder package. The update helper stages files in the Windows temporary directory. If the application does not close, no replacement occurs.

## Build

Build the Windows app with the .NET 10 SDK:

```powershell
dotnet build .\src\GameLoopPerformance\GameLoopPerformance.csproj
```

Run the cross-platform backup and temporary-file safety checks with:

```powershell
dotnet run --project .\tests\GameLoopPerformance.Core.Tests\GameLoopPerformance.Core.Tests.csproj
```

The WPF app requires Windows for runtime testing.
