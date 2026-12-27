using GameLoopPerformance.Core;
using GameLoopPerformance;

var temporaryRoot = Path.Combine(Path.GetTempPath(), $"gameloop-performance-tests-{Guid.NewGuid():N}");
var settingsRoot = Path.Combine(temporaryRoot, "Roaming", "Tencent", "GameLoop");
var backupRoot = Path.Combine(temporaryRoot, "Backups");
var outsideRoot = Path.Combine(temporaryRoot, "outside");
var tempRoot = Path.Combine(temporaryRoot, "Temp", "Tencent", "GameLoop");
Directory.CreateDirectory(settingsRoot);
Directory.CreateDirectory(outsideRoot);
Directory.CreateDirectory(tempRoot);

try
{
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
    var extractedUpdate = Path.Combine(temporaryRoot, "update.exe");
    using (var zip = System.IO.Compression.ZipFile.Open(updateArchive, System.IO.Compression.ZipArchiveMode.Create))
    using (var writer = new StreamWriter(zip.CreateEntry("GameLoopPerformance.exe").Open()))
    {
        await writer.WriteAsync("application");
    }

    var archiveHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(updateArchive)));
    await UpdateArchive.ExtractVerifiedAsync(updateArchive, archiveHash, extractedUpdate);
    Assert(await File.ReadAllTextAsync(extractedUpdate) == "application", "Verified update archive must extract its application.");
    await AssertThrowsAsync<InvalidDataException>(
        () => UpdateArchive.ExtractVerifiedAsync(updateArchive, new string('0', 64), Path.Combine(temporaryRoot, "tampered.exe")),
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

    Console.WriteLine("All core backup, cleanup, update, and priority recovery safety tests passed.");
}
finally
{
    if (Directory.Exists(temporaryRoot))
    {
        Directory.Delete(temporaryRoot, recursive: true);
    }
}

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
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
