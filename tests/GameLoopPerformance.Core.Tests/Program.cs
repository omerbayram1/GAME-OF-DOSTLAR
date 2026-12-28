using System.Reflection;
using System.Runtime.InteropServices;
using GameLoopPerformance.Core;
using GameLoopPerformance;

var temporaryRoot = Path.Combine(Path.GetTempPath(), $"gameloop-performance-tests-{Guid.NewGuid():N}");
var settingsRoot = Path.Combine(temporaryRoot, "Roaming", "Tencent", "GameLoop");
var backupRoot = Path.Combine(temporaryRoot, "Backups");
var outsideRoot = Path.Combine(temporaryRoot, "outside");
var tempRoot = Path.Combine(temporaryRoot, "Temp", "Tencent", "GameLoop");
var scanRoot = Path.Combine(temporaryRoot, "scan-root");
Directory.CreateDirectory(settingsRoot);
Directory.CreateDirectory(outsideRoot);
Directory.CreateDirectory(tempRoot);
Directory.CreateDirectory(Path.Combine(scanRoot, "nested"));

try
{
    if (OperatingSystem.IsWindowsVersionAtLeast(7))
    {
        TestGlSuiteDisplayApi();
    }

    Assert(ProcessorAffinityMask.Select(3, 0b10101010) == 0b00101010,
        "Processor selection should keep the requested number of available logical processors.");
    Assert(ProcessorAffinityMask.Select(1, 1UL << 63) == 1UL << 63,
        "Processor selection should support the highest affinity-mask bit.");
    AssertThrows<InvalidOperationException>(
        () => ProcessorAffinityMask.Select(3, 0b11),
        "Processor selection must reject counts larger than the available mask.");
    AssertThrows<ArgumentOutOfRangeException>(
        () => ProcessorAffinityMask.Select(0, ulong.MaxValue),
        "Processor selection must reject a zero processor count.");

    var drsSettingType = typeof(NvidiaProfileService).GetNestedType("DrsSetting", BindingFlags.NonPublic)!;
    Assert(Marshal.SizeOf(drsSettingType) == 12320 &&
           Marshal.OffsetOf(drsSettingType, "SettingId").ToInt32() == 4100 &&
           Marshal.OffsetOf(drsSettingType, "SettingLocation").ToInt32() == 4108 &&
           Marshal.OffsetOf(drsSettingType, "CurrentValue").ToInt32() == 8220,
        "NVIDIA DRS setting must match the native driver structure layout.");
    var drsApplicationType = typeof(NvidiaProfileService).GetNestedType("DrsApplication", BindingFlags.NonPublic)!;
    Assert(Marshal.SizeOf(drsApplicationType) == 20492,
        "NVIDIA DRS application must match the native driver structure layout.");

    await File.WriteAllTextAsync(Path.Combine(scanRoot, "nested", "Active.sav"), "game settings");
    await File.WriteAllBytesAsync(Path.Combine(scanRoot, "assets.pak"), new byte[128]);
    var fileScan = new GameFileScanService(
    [
        new GameFileScanRoot("Test GameLoop root", scanRoot),
        new GameFileScanRoot("Protected Tencent telemetry", scanRoot, IsProtected: true)
    ]).Scan();
    Assert(fileScan.IsComplete && fileScan.TotalFiles == 2 && fileScan.TotalBytes == 141,
        "Game file scan should walk allowed roots and aggregate file metadata.");
    Assert(fileScan.ConfigurationFiles.Count == 1 &&
           fileScan.ConfigurationFiles[0].RelativePath == "nested/Active.sav" &&
           fileScan.Roots[1].Status.Contains("taranmadı", StringComparison.OrdinalIgnoreCase),
        "Game file scan should report configuration paths and leave protected roots untouched.");
    var reportJson = System.Text.Json.JsonSerializer.Serialize(fileScan);
    Assert(!reportJson.Contains(scanRoot, StringComparison.OrdinalIgnoreCase) &&
           !reportJson.Contains("game settings", StringComparison.Ordinal),
        "Game file scan reports must omit absolute user paths and file contents.");

    Assert(UpdateReleaseTag.TryParse("gameloop-performance-v0.1.4", out var updateVersion) &&
           updateVersion == new Version(0, 1, 4), "GameLoop release tags should provide their version.");
    Assert(!UpdateReleaseTag.TryParse("v1.0.15", out _) &&
           !UpdateReleaseTag.TryParse("sürüm1", out _) &&
           !UpdateReleaseTag.TryParse("gameloop-performance-v1.2", out _) &&
           !UpdateReleaseTag.TryParse("gameloop-performance-v1.2.3-beta", out _),
        "Unrelated or malformed releases must not be treated as GameLoop updates.");

    var settingsFile = Path.Combine(settingsRoot, "settings.ini");
    var executableFile = Path.Combine(settingsRoot, "GameLoop.exe");
    var outsideFile = Path.Combine(outsideRoot, "settings.ini");
    await File.WriteAllTextAsync(settingsFile, "quality=balanced");
    await File.WriteAllTextAsync(executableFile, "do not back up");
    await File.WriteAllTextAsync(outsideFile, "outside allowed path");

    var service = new BackupService(backupRoot, [settingsRoot]);
    var eligible = service.FindEligibleFiles();
    Assert(eligible.Count == 1 && eligible[0] == settingsFile, "Only allowlisted settings should be selected.");

    var backupDirectory = await service.CreateBackupAsync(eligible, "7.0.176.0");
    await File.WriteAllTextAsync(settingsFile, "quality=changed");
    var restore = await service.RestoreAsync(backupDirectory, "7.0.209.0", overwriteExisting: true);

    Assert(await File.ReadAllTextAsync(settingsFile) == "quality=balanced", "Restore should bring back the saved settings.");
    Assert(restore.VersionChanged, "Restore should report a GameLoop version change.");
    Assert(restore.SafetyBackupDirectory is not null, "Restore should preserve the current settings before overwriting.");
    Assert(service.ListBackups().Count == 2, "The original and pre-restore backups should both be listed.");

    File.Delete(settingsFile);
    var missingFileRestore = await service.RestoreAsync(backupDirectory, "7.0.209.0", overwriteExisting: true);
    Assert(await File.ReadAllTextAsync(settingsFile) == "quality=balanced", "Restore should recreate a missing settings file.");
    Assert(missingFileRestore.SafetyBackupDirectory is null, "A missing destination should not create an unnecessary safety backup.");

    var tamperedBackup = await service.CreateBackupAsync([settingsFile], "7.0.209.0");
    var manifest = System.Text.Json.JsonDocument.Parse(
        await File.ReadAllTextAsync(Path.Combine(tamperedBackup, "manifest.json")));
    var payloadName = manifest.RootElement.GetProperty("Entries")[0].GetProperty("BackupFile").GetString()!;
    await File.WriteAllTextAsync(Path.Combine(tamperedBackup, payloadName), "tampered");
    await AssertThrowsAsync<InvalidDataException>(
        () => service.RestoreAsync(tamperedBackup, "7.0.209.0", overwriteExisting: true),
        "Corrupted backup payloads must be rejected.");

    await AssertThrowsAsync<InvalidOperationException>(
        () => service.CreateBackupAsync([executableFile], "7.0.209.0"),
        "Executable files must not be backed up.");
    await AssertThrowsAsync<UnauthorizedAccessException>(
        () => service.CreateBackupAsync([outsideFile], "7.0.209.0"),
        "Files outside approved user settings folders must be rejected.");

    var staleFile = Path.Combine(tempRoot, "old-cache.tmp");
    var recentFile = Path.Combine(tempRoot, "recent-cache.tmp");
    await File.WriteAllTextAsync(staleFile, "old");
    await File.WriteAllTextAsync(recentFile, "recent");
    var now = DateTime.UtcNow;
    File.SetLastWriteTimeUtc(staleFile, now.AddDays(-10));
    File.SetLastWriteTimeUtc(recentFile, now.AddDays(-2));
    var cleanup = new TempCleanupService([tempRoot]);
    var staleFiles = cleanup.FindStaleFiles(now, TimeSpan.FromDays(7));
    Assert(staleFiles.Count == 1 && staleFiles[0].Path == staleFile, "Cleanup preview should only include files older than the cutoff.");
    var cleanupResult = await cleanup.DeleteStaleFilesAsync(staleFiles, now, TimeSpan.FromDays(7));
    Assert(cleanupResult.DeletedFiles == 1 && cleanupResult.DeletedBytes == 3, "Cleanup should report deleted file count and bytes.");
    Assert(!File.Exists(staleFile) && File.Exists(recentFile), "Cleanup must preserve recent files.");
    await AssertThrowsAsync<UnauthorizedAccessException>(
        () => cleanup.DeleteStaleFilesAsync(
            [new CleanupCandidate(outsideFile, 0, now.AddDays(-10))],
            now,
            TimeSpan.FromDays(7)),
        "Cleanup must reject files outside its exact approved temporary folders.");
    Assert(File.Exists(outsideFile), "Rejected cleanup paths must remain untouched.");

    var updateArchive = Path.Combine(temporaryRoot, "update.zip");
    var extractedUpdateDirectory = Path.Combine(temporaryRoot, "update-package");
    using (var zip = System.IO.Compression.ZipFile.Open(updateArchive, System.IO.Compression.ZipArchiveMode.Create))
    using (var writer = new StreamWriter(zip.CreateEntry("GameLoopPerformance.exe").Open()))
    {
        await writer.WriteAsync("application");
    }
    using (var zip = System.IO.Compression.ZipFile.Open(updateArchive, System.IO.Compression.ZipArchiveMode.Update))
    using (var writer = new StreamWriter(zip.CreateEntry("GameLoopPerformance.Core.dll").Open()))
    {
        await writer.WriteAsync("core");
    }

    var archiveHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(updateArchive)));
    await UpdateArchive.ExtractVerifiedAsync(updateArchive, archiveHash, extractedUpdateDirectory);
    Assert(await File.ReadAllTextAsync(Path.Combine(extractedUpdateDirectory, "GameLoopPerformance.exe")) == "application",
        "Verified update archive must extract its application.");
    Assert(await File.ReadAllTextAsync(Path.Combine(extractedUpdateDirectory, "GameLoopPerformance.Core.dll")) == "core",
        "Verified update archives must preserve publish-folder dependencies.");
    await AssertThrowsAsync<InvalidDataException>(
        () => UpdateArchive.ExtractVerifiedAsync(updateArchive, new string('0', 64), Path.Combine(temporaryRoot, "tampered-package")),
        "Update archives with an incorrect checksum must be rejected.");

    var unsafeArchive = Path.Combine(temporaryRoot, "unsafe.zip");
    using (var zip = System.IO.Compression.ZipFile.Open(unsafeArchive, System.IO.Compression.ZipArchiveMode.Create))
    using (var writer = new StreamWriter(zip.CreateEntry("../GameLoopPerformance.exe").Open()))
    {
        await writer.WriteAsync("application");
    }

    var unsafeHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(unsafeArchive)));
    await AssertThrowsAsync<InvalidDataException>(
        () => UpdateArchive.ExtractVerifiedAsync(unsafeArchive, unsafeHash, Path.Combine(temporaryRoot, "unsafe.exe")),
        "Update archives must reject path traversal entries.");

    var nestedExecutableArchive = Path.Combine(temporaryRoot, "nested-executable.zip");
    using (var zip = System.IO.Compression.ZipFile.Open(nestedExecutableArchive, System.IO.Compression.ZipArchiveMode.Create))
    using (var writer = new StreamWriter(zip.CreateEntry("nested/GameLoopPerformance.exe").Open()))
    {
        await writer.WriteAsync("application");
    }

    var nestedExecutableHash = Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(nestedExecutableArchive)));
    await AssertThrowsAsync<InvalidDataException>(
        () => UpdateArchive.ExtractVerifiedAsync(
            nestedExecutableArchive, nestedExecutableHash, Path.Combine(temporaryRoot, "nested-package")),
        "Update archives must contain the application executable at the package root.");

    var priorityState = Path.Combine(temporaryRoot, "priority-state.json");
    var priorityService = new GraphicsProcessPriorityService(priorityState);
    using (var current = System.Diagnostics.Process.GetCurrentProcess())
    {
        await File.WriteAllTextAsync(priorityState, System.Text.Json.JsonSerializer.Serialize(new[]
        {
            new { ProcessId = int.MaxValue, StartTicks = 1L, ExecutablePath = "missing.exe", OriginalPriority = 32 },
            new { ProcessId = current.Id, StartTicks = current.StartTime.ToUniversalTime().Ticks - 1, ExecutablePath = "wrong.exe", OriginalPriority = 32 }
        }));
        priorityService.Restore();
        Assert(!File.Exists(priorityState), "Exited or reused process IDs must not be modified or block recovery.");

        await File.WriteAllTextAsync(priorityState, System.Text.Json.JsonSerializer.Serialize(new[]
        {
            new { ProcessId = current.Id, StartTicks = current.StartTime.ToUniversalTime().Ticks, ExecutablePath = "wrong.exe", OriginalPriority = 32 }
        }));
        await AssertThrowsAsync<AggregateException>(
            () => { priorityService.Restore(); return Task.CompletedTask; },
            "Recovery must reject a live process outside approved GameLoop paths.");
        Assert(File.Exists(priorityState), "Rejected recovery entries must be retained.");
    }

    await File.WriteAllTextAsync(priorityState, "invalid json");
    await AssertThrowsAsync<System.Text.Json.JsonException>(
        () => { priorityService.Restore(); return Task.CompletedTask; },
        "Invalid priority recovery data must not be silently discarded.");
    Assert(File.Exists(priorityState), "Invalid priority recovery data must be retained for investigation.");

    var profileState = Path.Combine(temporaryRoot, "launch-profiles.json");
    var profileStore = new LaunchProfileStore(profileState);
    var profile = new LaunchProfile(
        "PUBG Dengeli",
        Guid.Parse("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"),
        2,
        1920,
        1440,
        320,
        true,
        0,
        unchecked((int)0x60925292),
        true,
        @"C:\Tencent\GameLoop\GameLoop.exe",
        null,
        4);
    profileStore.Save([profile]);
    Assert(profileStore.Load().Count == 1 &&
           profileStore.Load()[0].Name == "PUBG Dengeli" &&
           profileStore.Load()[0].GameLoopProcessorCount == 4,
        "Named launch profiles should persist and reload processor selection.");
    await File.WriteAllTextAsync(profileState,
        """
        [{
          "Name":"Older profile",
          "PowerPlanId":"8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
          "GpuPreference":2,
          "ResolutionWidth":1920,
          "ResolutionHeight":1080,
          "ResolutionDpi":320,
          "NvidiaEnabled":false,
          "NvidiaTextureQuality":0,
          "NvidiaVSync":0,
          "HighPriority":false,
          "LaunchPath":null,
          "ShortcutPath":null
        }]
        """);
    Assert(profileStore.Load().Count == 1 &&
           profileStore.Load()[0].GameLoopProcessorCount is null,
        "Older launch profiles without processor selection should remain compatible.");
    await File.WriteAllTextAsync(profileState, System.Text.Json.JsonSerializer.Serialize(
        new[] { profile with { GameLoopProcessorCount = 65 } }));
    Assert(profileStore.Load().Count == 0,
        "Launch profiles with an invalid processor count should be rejected.");

    var historyState = Path.Combine(temporaryRoot, "performance-history.json");
    var historyStore = new PerformanceHistoryStore(historyState, maximumPoints: 2);
    historyStore.Append(new PerformanceHistoryPoint(DateTimeOffset.UtcNow, 12.5, 1024, 4096));
    historyStore.Append(new PerformanceHistoryPoint(DateTimeOffset.UtcNow, 25.0, 2048, 4096));
    historyStore.Append(new PerformanceHistoryPoint(DateTimeOffset.UtcNow, 37.5, 3072, 4096));
    Assert(historyStore.Load().Count == 2 &&
           historyStore.Load()[1].CpuPercent == 37.5,
        "Performance history should remain bounded and retain the newest samples.");

    Console.WriteLine("All backup, cleanup, update, profiles, processor affinity, history, process recovery, file-scan privacy, and NVIDIA DRS layout checks passed.");
}
finally
{
    if (Directory.Exists(temporaryRoot))
    {
        Directory.Delete(temporaryRoot, recursive: true);
    }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows7.0")]
static void TestGlSuiteDisplayApi()
{
    var size = new GLPerfomanceSuite.Core.GameLoopPixelSize(1920, 1080);
    var display = GLPerfomanceSuite.Core.GameLoopPubgStore.ExactDisplay(size, 60);
    Assert(display is not null && display.FrameRate == 60 &&
           display.TargetResolution is { Width: 1920, Height: 1080 },
        "The supplied GLSuite API should preserve the requested display dimensions and FPS.");
}

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static void AssertThrows<TException>(Action action, string message)
    where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }

    throw new InvalidOperationException(message);
}

static async Task AssertThrowsAsync<TException>(Func<Task> action, string message)
    where TException : Exception
{
    try
    {
        await action();
    }
    catch (TException)
    {
        return;
    }

    throw new InvalidOperationException(message);
}
