using System.Security.Cryptography;
using System.Text.Json;

namespace GameLoopPerformance.Core;

public sealed class BackupService
{
    private const int CurrentSchemaVersion = 1;
    private const long MaximumFileSize = 64 * 1024 * 1024;
    private const long MaximumBackupSize = 1024L * 1024 * 1024;
    private const string ManifestName = "manifest.json";

    private static readonly HashSet<string> SafeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cfg", ".conf", ".ini", ".json", ".properties", ".xml"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _backupRoot;
    private readonly string[] _allowedRoots;
    private readonly StringComparison _pathComparison;

    public BackupService(string backupRoot, IEnumerable<string> allowedRoots)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupRoot);
        ArgumentNullException.ThrowIfNull(allowedRoots);

        _pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        _backupRoot = Path.GetFullPath(backupRoot);
        _allowedRoots = allowedRoots
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();

        if (_allowedRoots.Length == 0)
        {
            throw new ArgumentException("At least one allowed source directory is required.", nameof(allowedRoots));
        }
    }

    public static BackupService CreateDefault()
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new BackupService(
            Path.Combine(local, "GameLoopPerformance", "Backups"),
            [
                Path.Combine(roaming, "Tencent", "GameLoop"),
                Path.Combine(roaming, "Tencent", "Androws")
            ]);
    }

    public IReadOnlyList<string> FindEligibleFiles()
    {
        var files = new List<string>();
        foreach (var root in _allowedRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            EnumerateFilesSafely(root, files);
        }

        return files
            .Where(IsEligibleFile)
            .OrderBy(static path => path, OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<string> CreateBackupAsync(
        IEnumerable<string> sourceFiles,
        string gameLoopVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceFiles);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameLoopVersion);

        var files = sourceFiles.Select(Path.GetFullPath).Distinct(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        if (files.Length == 0)
        {
            throw new InvalidOperationException("No eligible settings files were found to back up.");
        }

        foreach (var file in files)
        {
            ValidateSource(file);
        }

        Directory.CreateDirectory(_backupRoot);
        var backupDirectory = Path.Combine(
            _backupRoot,
            $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDirectory);

        try
        {
            var entries = new List<BackupEntry>(files.Length);
            long totalBytes = 0;
            var payloadDirectory = Path.Combine(backupDirectory, "files");
            Directory.CreateDirectory(payloadDirectory);

            for (var index = 0; index < files.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var source = files[index];
                var info = new FileInfo(source);
                if (info.Length > MaximumFileSize)
                {
                    throw new InvalidOperationException($"File exceeds the 64 MiB backup limit: {source}");
                }

                var backupFile = Path.Combine(payloadDirectory, $"{index:D5}-{Path.GetFileName(source)}");
                var (length, hash) = await CopyAndHashAsync(
                    source,
                    backupFile,
                    MaximumFileSize,
                    cancellationToken);
                if (length > MaximumFileSize)
                {
                    throw new InvalidOperationException($"File exceeds the 64 MiB backup limit: {source}");
                }

                totalBytes = checked(totalBytes + length);
                if (totalBytes > MaximumBackupSize)
                {
                    throw new InvalidOperationException("The settings backup exceeds the 1 GiB limit.");
                }

                entries.Add(new BackupEntry(source, Path.GetRelativePath(backupDirectory, backupFile), length, hash));
            }

            var manifest = new BackupManifest(CurrentSchemaVersion, DateTimeOffset.UtcNow, gameLoopVersion, entries);
            var manifestPath = Path.Combine(backupDirectory, ManifestName);
            await using var manifestStream = File.Create(manifestPath);
            await JsonSerializer.SerializeAsync(manifestStream, manifest, JsonOptions, cancellationToken);
            return backupDirectory;
        }
        catch
        {
            Directory.Delete(backupDirectory, recursive: true);
            throw;
        }
    }

    public IReadOnlyList<BackupSummary> ListBackups()
    {
        if (!Directory.Exists(_backupRoot))
        {
            return [];
        }

        var summaries = new List<BackupSummary>();
        foreach (var directory in Directory.EnumerateDirectories(_backupRoot))
        {
            var manifestPath = Path.Combine(directory, ManifestName);
            if (!File.Exists(manifestPath))
            {
                continue;
            }

            var manifest = ReadManifest(manifestPath);
            summaries.Add(new BackupSummary(
                directory,
                manifest.CreatedAt,
                manifest.GameLoopVersion,
                manifest.Entries.Count));
        }

        return summaries.OrderByDescending(static backup => backup.CreatedAt).ToArray();
    }

    public async Task<RestoreResult> RestoreAsync(
        string backupDirectory,
        string currentGameLoopVersion,
        bool overwriteExisting,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(currentGameLoopVersion);

        var fullBackupDirectory = Path.GetFullPath(backupDirectory);
        if (!IsWithinRoot(fullBackupDirectory, _backupRoot))
        {
            throw new UnauthorizedAccessException("The selected backup is outside the application backup folder.");
        }

        var manifest = ReadManifest(Path.Combine(fullBackupDirectory, ManifestName));
        var validatedEntries = manifest.Entries.Select(entry =>
        {
            ValidateTargetPath(Path.GetFullPath(entry.OriginalPath));
            var payload = Path.GetFullPath(Path.Combine(fullBackupDirectory, entry.BackupFile));
            if (!IsWithinRoot(payload, fullBackupDirectory))
            {
                throw new InvalidDataException("The backup manifest contains an invalid payload path.");
            }

            return (Entry: entry, Payload: payload);
        }).ToArray();

        foreach (var item in validatedEntries)
        {
            if (!File.Exists(item.Payload))
            {
                throw new InvalidDataException($"Backup payload is missing: {item.Entry.BackupFile}");
            }

            var (length, hash) = await HashFileAsync(item.Payload, cancellationToken);
            if (length != item.Entry.Length || !string.Equals(hash, item.Entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Backup payload failed integrity verification: {item.Entry.BackupFile}");
            }

            if (File.Exists(item.Entry.OriginalPath) && !overwriteExisting)
            {
                throw new IOException($"Restore would overwrite an existing file: {item.Entry.OriginalPath}");
            }
        }

        string? safetyBackup = null;
        var existingFiles = validatedEntries
            .Select(static item => item.Entry.OriginalPath)
            .Where(File.Exists)
            .ToArray();
        if (existingFiles.Length > 0)
        {
            safetyBackup = await CreateBackupAsync(existingFiles, currentGameLoopVersion, cancellationToken);
        }

        var restored = 0;
        foreach (var item in validatedEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destination = item.Entry.OriginalPath;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var temporaryFile = Path.Combine(
                Path.GetDirectoryName(destination)!,
                $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.restore");

            try
            {
                File.Copy(item.Payload, temporaryFile);
                File.Move(temporaryFile, destination, overwrite: true);
                restored++;
            }
            finally
            {
                if (File.Exists(temporaryFile))
                {
                    File.Delete(temporaryFile);
                }
            }
        }

        return new RestoreResult(manifest.GameLoopVersion, currentGameLoopVersion, restored, safetyBackup);
    }

    private static void EnumerateFilesSafely(string root, ICollection<string> files)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
        {
            var directoryInfo = new DirectoryInfo(directory);
            if ((directoryInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(directory))
            {
                files.Add(file);
            }

            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                pending.Push(child);
            }
        }
    }

    private bool IsEligibleFile(string file)
    {
        if (!IsWithinAllowedRoot(file) || !SafeExtensions.Contains(Path.GetExtension(file)))
        {
            return false;
        }

        return (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0;
    }

    private void ValidateSource(string file)
    {
        ValidateTargetPath(file);

        if (!File.Exists(file))
        {
            throw new FileNotFoundException("Settings file does not exist.", file);
        }
    }

    private void ValidateTargetPath(string file)
    {
        if (!IsWithinAllowedRoot(file))
        {
            throw new UnauthorizedAccessException($"File is outside the allowed GameLoop settings folders: {file}");
        }

        if (!SafeExtensions.Contains(Path.GetExtension(file)))
        {
            throw new InvalidOperationException($"File type is not eligible for settings backup or restore: {file}");
        }

        var root = _allowedRoots.First(path => IsWithinRoot(file, path));
        var relativePath = Path.GetRelativePath(root, file);
        var currentPath = root;
        if (Directory.Exists(currentPath) &&
            (File.GetAttributes(currentPath) & FileAttributes.ReparsePoint) != 0)
        {
            throw new UnauthorizedAccessException($"Symbolic links are not included in backups: {root}");
        }

        foreach (var segment in relativePath.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            currentPath = Path.Combine(currentPath, segment);
            if ((File.Exists(currentPath) || Directory.Exists(currentPath)) &&
                (File.GetAttributes(currentPath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new UnauthorizedAccessException($"Symbolic links are not included in backups: {currentPath}");
            }
        }
    }

    private bool IsWithinAllowedRoot(string path) =>
        _allowedRoots.Any(root => IsWithinRoot(path, root));

    private bool IsWithinRoot(string path, string root)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var normalizedPath = Path.GetFullPath(path);
        var rootWithSeparator = normalizedRoot + Path.DirectorySeparatorChar;
        return normalizedPath.StartsWith(rootWithSeparator, _pathComparison);
    }

    private static BackupManifest ReadManifest(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Backup manifest was not found.", path);
        }

        using var stream = File.OpenRead(path);
        var manifest = JsonSerializer.Deserialize<BackupManifest>(stream, JsonOptions)
            ?? throw new InvalidDataException("Backup manifest is empty or invalid.");
        if (manifest.SchemaVersion != CurrentSchemaVersion ||
            manifest.Entries is null ||
            manifest.Entries.Count == 0 ||
            string.IsNullOrWhiteSpace(manifest.GameLoopVersion))
        {
            throw new InvalidDataException("Backup manifest version is unsupported or has no files.");
        }

        return manifest;
    }

    private static async Task<(long Length, string Hash)> CopyAndHashAsync(
        string source,
        string destination,
        long maximumLength,
        CancellationToken cancellationToken)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long length = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) != 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            hash.AppendData(buffer, 0, read);
            length += read;
            if (length > maximumLength)
            {
                throw new InvalidOperationException($"File exceeds the 64 MiB backup limit: {source}");
            }
        }

        return (length, Convert.ToHexString(hash.GetHashAndReset()));
    }

    private static async Task<(long Length, string Hash)> HashFileAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return (stream.Length, Convert.ToHexString(hash));
    }
}
