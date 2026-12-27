namespace GameLoopPerformance.Core;

public sealed record CleanupCandidate(string Path, long Length, DateTime LastWriteTimeUtc);

public sealed record CleanupResult(int DeletedFiles, long DeletedBytes, IReadOnlyList<string> Errors);

public sealed class TempCleanupService
{
    private readonly string[] _roots;
    private readonly StringComparison _pathComparison;

    public TempCleanupService(IEnumerable<string> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        _pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        _roots = roots
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();

        if (_roots.Length == 0)
        {
            throw new ArgumentException("At least one temporary directory is required.", nameof(roots));
        }
    }

    public static TempCleanupService CreateDefault()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return new TempCleanupService(
        [
            Path.Combine(local, "Temp", "Tencent", "GameLoop"),
            Path.Combine(local, "Temp", "Tencent", "Androws"),
            Path.Combine(windows, "Temp", "Tencent", "GameLoop"),
            Path.Combine(roaming, "Tencent", "beacon", "androws"),
            Path.Combine(local, "Temp", "AndroidEmulator")
        ]);
    }

    public IReadOnlyList<CleanupCandidate> FindStaleFiles(DateTime nowUtc, TimeSpan minimumAge)
    {
        if (minimumAge <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumAge), "Minimum age must be positive.");
        }

        var cutoff = nowUtc.ToUniversalTime() - minimumAge;
        var candidates = new List<CleanupCandidate>();
        foreach (var root in _roots)
        {
            if (!Directory.Exists(root) || IsReparsePoint(root))
            {
                continue;
            }

            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.TryPop(out var directory))
            {
                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    if (IsReparsePoint(file))
                    {
                        continue;
                    }

                    var info = new FileInfo(file);
                    if (info.LastWriteTimeUtc < cutoff)
                    {
                        candidates.Add(new CleanupCandidate(info.FullName, info.Length, info.LastWriteTimeUtc));
                    }
                }

                foreach (var child in Directory.EnumerateDirectories(directory))
                {
                    if (!IsReparsePoint(child))
                    {
                        pending.Push(child);
                    }
                }
            }
        }

        return candidates;
    }

    public Task<CleanupResult> DeleteStaleFilesAsync(
        IEnumerable<CleanupCandidate> candidates,
        DateTime nowUtc,
        TimeSpan minimumAge,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (minimumAge <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumAge), "Minimum age must be positive.");
        }

        var cutoff = nowUtc.ToUniversalTime() - minimumAge;
        var deletedFiles = 0;
        long deletedBytes = 0;
        var errors = new List<string>();

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(candidate.Path);
            if (!IsWithinAllowedRoot(path))
            {
                throw new UnauthorizedAccessException($"File is outside the approved temporary folders: {path}");
            }

            if (!File.Exists(path) || IsReparsePoint(path))
            {
                continue;
            }

            var info = new FileInfo(path);
            if (info.LastWriteTimeUtc >= cutoff)
            {
                continue;
            }

            try
            {
                var length = info.Length;
                File.Delete(path);
                deletedFiles++;
                deletedBytes = checked(deletedBytes + length);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{path}: {exception.Message}");
            }
        }

        return Task.FromResult(new CleanupResult(deletedFiles, deletedBytes, errors));
    }

    private bool IsWithinAllowedRoot(string path) =>
        _roots.Any(root =>
        {
            var normalizedRoot = Path.TrimEndingDirectorySeparator(root);
            var rootWithSeparator = normalizedRoot + Path.DirectorySeparatorChar;
            return path.StartsWith(rootWithSeparator, _pathComparison);
        });

    private static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
}
