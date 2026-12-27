namespace GameLoopPerformance.Core;

public sealed record BackupManifest(
    int SchemaVersion,
    DateTimeOffset CreatedAt,
    string GameLoopVersion,
    IReadOnlyList<BackupEntry> Entries);

public sealed record BackupEntry(
    string OriginalPath,
    string BackupFile,
    long Length,
    string Sha256);

public sealed record RestoreResult(
    string BackupGameLoopVersion,
    string CurrentGameLoopVersion,
    int RestoredFiles,
    string? SafetyBackupDirectory)
{
    public bool VersionChanged =>
        !string.Equals(BackupGameLoopVersion, CurrentGameLoopVersion, StringComparison.OrdinalIgnoreCase);
}

public sealed record BackupSummary(
    string Directory,
    DateTimeOffset CreatedAt,
    string GameLoopVersion,
    int FileCount);
