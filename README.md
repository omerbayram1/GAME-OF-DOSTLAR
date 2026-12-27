# GameLoop Performance

A Windows WPF utility for monitoring system load, inspecting GameLoop-related settings, and launching GameLoop with reversible Windows performance preferences.

## Features

- Dark dashboard with navigation for performance, inventory and user settings backups.
- Shows live system CPU and memory usage.
- Inventories the GameLoop paths, shortcuts, registry keys, service, firewall application paths, installed GameLoop executables, GPU preferences, Vulkan/OpenGL loader files, display adapters, and the current hardware-accelerated GPU scheduling value.
- Read-only system diagnostics report the Windows version, WMI-reported current adapter display modes, CPU firmware virtualization and hypervisor status, optional virtualization features, VBS, memory integrity, and the `GLABoxSup` driver service record. Some checks require Windows components or elevated access; errors and unavailable data are reported rather than treated as disabled. A service record does not establish that the driver is healthy, and a WMI display mode is not the monitor's maximum refresh rate.
- Selects an installed Windows power plan, enables Windows Game Mode, and applies the selected Windows GPU preference (high performance, default, or power saving) to detected GameLoop executables before launch.
- Starts the selected GameLoop application executable through the Windows shell so Windows can request elevation when required. Approve the UAC prompt with the current Windows account; per-user GPU settings may not apply if a different account is used. PUBG Mobile Beta is launched from inside the emulator.
- Saves original power-plan and registry values before changing them. The app restores them on normal close and attempts recovery at its next start if the previous session did not close cleanly.
- Previews and, after confirmation, removes only GameLoop-related temporary files older than seven days. It does not delete install files, game assets, or user settings.
- Backs up/restores allowlisted user configuration files with SHA-256 integrity checks and a safety backup before overwrite. A GameLoop version mismatch is shown before restore.
- Detects OpenGL/Vulkan runtime and driver registration. It does not copy DLLs into GameLoop or Windows folders; those components must come from official GPU drivers. Windows cannot safely force GameLoop's Android rendering backend externally, so select OpenGL/Vulkan through GameLoop's supported settings. Hardware-accelerated GPU scheduling is read-only because changing it may require rebooting and supported hardware.
- The graphics and input pages explain manual settings. The app cannot read, change, or verify GameLoop's renderer, game resolution/FPS, key mapping, or WASD speed; it does not pretend these settings have been applied. Windows GPU preference records do not prove which GPU the game actually uses.
- Registry keys other than the session's GPU/Game Mode preferences, GameLoopService, and firewall rules remain read-only; the utility does not disable services or open firewall ports.

Configuration backups are stored in `%LocalAppData%\GameLoopPerformance\Backups`. Only `.cfg`, `.conf`, `.ini`, `.json`, `.properties`, and `.xml` files under the current user's GameLoop/Androws roaming folders are included. Limits are 64 MiB per file and 1 GiB per backup.

## In-app updates

The app automatically checks public releases in `omerbayram1/GAME-OF-DOSTLAR` at startup without a GitHub token. Only published, non-prerelease tags named `gameloop-performance-v<major>.<minor>.<patch>` are considered. When an update is available, the app asks before downloading and installing. A new release must include a `GameLoopPerformance-v<version>-win-x64.zip` asset with GitHub's SHA-256 digest; the archive must contain only `GameLoopPerformance.exe`. The application verifies the archive against the digest provided by GitHub, then replaces its executable and restarts, preserving a copy of the previous executable alongside it. The digest checks transfer integrity; it is not a publisher signature.

Extract the app to a user-writable folder before updating. Updating from a protected folder such as `Program Files` may fail due to permissions. Version 0.1.4 must be downloaded and installed manually once: earlier versions use the previous private repository and cannot find releases in the new location. The update helper stages files in the Windows temporary directory. If the application does not close, no replacement occurs.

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
