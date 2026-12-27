using System.Diagnostics;
using System.IO;

namespace GameLoopPerformance;

public sealed record GameFileScanRoot(string Label, string Path, bool IsProtected = false);
public sealed record GameFileScanProgress(string RootLabel, int FilesScanned);
public sealed record GameFileScanRootResult(string RootLabel, string Status, int FileCount, long Bytes, int Errors);
public sealed record GameFileScanFile(
    string Category,
    string RootLabel,
    string RelativePath,
    long Bytes,
    DateTime LastWriteTimeUtc,
    string? ProductVersion = null);
public sealed record GameFileScanExtension(string Extension, int FileCount, long Bytes);

public sealed record GameFileScanReport(
    DateTime ScannedAtUtc,
    bool IsComplete,
    bool ConfigurationFilesTruncated,
    string? StopReason,
    int TotalFiles,
    long TotalBytes,
    IReadOnlyList<GameFileScanRootResult> Roots,
    IReadOnlyList<GameFileScanExtension> Extensions,
    IReadOnlyList<GameFileScanFile> ConfigurationFiles,
    IReadOnlyList<GameFileScanFile> LargestFiles);

public sealed class GameFileScanService
{
    private const int MaximumFiles = 1_000_000;
    private const int MaximumConfigurationFiles = 20_000;
    private const int MaximumLargestFiles = 50;
    private static readonly TimeSpan MaximumScanDuration = TimeSpan.FromMinutes(3);
    private static readonly HashSet<string> ConfigurationExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cfg", ".conf", ".dat", ".db", ".ini", ".json", ".properties", ".sav", ".sqlite", ".xml"
    };
    private static readonly HashSet<string> GameLoopExecutableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "GameLoop.exe", "GameLoopAssistant.exe", "GameLoopEmulator.exe", "GameLoopLauncher.exe",
        "GameLoopVm.exe", "GLABoxHeadless.exe"
    };
    private readonly IReadOnlyList<GameFileScanRoot> _roots;

    public GameFileScanService()
        : this(GetDefaultRoots())
    {
    }

    public GameFileScanService(IEnumerable<GameFileScanRoot> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        _roots = roots.ToArray();
    }

    public static IReadOnlyList<GameFileScanRoot> GetDefaultRoots()
    {
        var roots = new List<GameFileScanRoot>();
        foreach (var programFiles in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
                 }
                 .Where(static path => !string.IsNullOrWhiteSpace(path))
                 .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            roots.Add(new GameFileScanRoot(
                "GameLoop kurulumu", Path.Combine(programFiles, "Tencent", "GameLoop")));
            roots.Add(new GameFileScanRoot(
                "GameLoop verileri", Path.Combine(programFiles, "Tencent", "GameLoopData")));
        }

        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        roots.AddRange(
        [
            new("Kullanıcı GameLoop verileri", Path.Combine(roaming, "Tencent", "GameLoop")),
            new("Kullanıcı Androws verileri", Path.Combine(roaming, "Tencent", "Androws")),
            new("GameLoop geçici dosyaları", Path.Combine(local, "Temp", "Tencent", "GameLoop")),
            new("Androws geçici dosyaları", Path.Combine(local, "Temp", "Tencent", "Androws")),
            new("Windows GameLoop geçici dosyaları", Path.Combine(windows, "Temp", "Tencent", "GameLoop")),
            new("Android emülatör geçici dosyaları", Path.Combine(local, "Temp", "AndroidEmulator")),
            new("Paylaşılan Tencent telemetrisi (korunur)",
                Path.Combine(roaming, "Tencent", "beacon", "androws"), IsProtected: true)
        ]);

        return roots;
    }

    public GameFileScanReport Scan(
        IProgress<GameFileScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var startedAt = Stopwatch.StartNew();
        var scannedAt = DateTime.UtcNow;
        var rootResults = new List<GameFileScanRootResult>(_roots.Count);
        var extensionTotals = new Dictionary<string, (int Count, long Bytes)>(StringComparer.OrdinalIgnoreCase);
        var configurationFiles = new List<GameFileScanFile>();
        var largestFiles = new PriorityQueue<GameFileScanFile, long>();
        var totalFiles = 0;
        long totalBytes = 0;
        var configurationFileCount = 0;
        var complete = true;
        var stopScanning = false;
        string? stopReason = null;

        foreach (var root in _roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (root.IsProtected)
            {
                rootResults.Add(new GameFileScanRootResult(root.Label, "Korunuyor; taranmadı", 0, 0, 0));
                continue;
            }

            try
            {
                var attributes = File.GetAttributes(root.Path);
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    rootResults.Add(new GameFileScanRootResult(root.Label, "Bulunamadı", 0, 0, 0));
                    continue;
                }

                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    rootResults.Add(new GameFileScanRootResult(root.Label, "Bağlantı noktası; atlandı", 0, 0, 0));
                    continue;
                }
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                rootResults.Add(new GameFileScanRootResult(root.Label, "Bulunamadı", 0, 0, 0));
                continue;
            }
            catch (Exception exception) when (IsExpectedScanException(exception))
            {
                rootResults.Add(new GameFileScanRootResult(root.Label, "Erişim hatası", 0, 0, 1));
                complete = false;
                stopReason ??= "Bazı GameLoop klasörleri erişim hatası nedeniyle okunamadı.";
                continue;
            }

            var rootFileCount = 0;
            long rootBytes = 0;
            var errors = 0;
            var pending = new Stack<string>();
            pending.Push(root.Path);
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (totalFiles >= MaximumFiles)
                {
                    complete = false;
                    stopScanning = true;
                    stopReason = $"Güvenlik sınırı nedeniyle ilk {MaximumFiles:N0} dosya tarandı.";
                    break;
                }

                if (startedAt.Elapsed >= MaximumScanDuration)
                {
                    complete = false;
                    stopScanning = true;
                    stopReason = "Tarama üç dakika sonunda güvenli biçimde durduruldu.";
                    break;
                }

                var directory = pending.Pop();
                IEnumerable<string> entries;
                try
                {
                    entries = Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.TopDirectoryOnly);
                }
                catch (Exception exception) when (IsExpectedScanException(exception))
                {
                    errors++;
                    continue;
                }

                try
                {
                    foreach (var entry in entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (totalFiles >= MaximumFiles || startedAt.Elapsed >= MaximumScanDuration)
                        {
                            complete = false;
                            stopScanning = true;
                            stopReason = totalFiles >= MaximumFiles
                                ? $"Güvenlik sınırı nedeniyle ilk {MaximumFiles:N0} dosya tarandı."
                                : "Tarama üç dakika sonunda güvenli biçimde durduruldu.";
                            break;
                        }

                        try
                        {
                            var attributes = File.GetAttributes(entry);
                            if ((attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                continue;
                            }

                            if ((attributes & FileAttributes.Directory) != 0)
                            {
                                pending.Push(entry);
                                continue;
                            }

                            var file = new FileInfo(entry);
                            var relativePath = Path.GetRelativePath(root.Path, entry).Replace('\\', '/');
                            var extension = file.Extension;
                            totalFiles++;
                            rootFileCount++;
                            totalBytes += file.Length;
                            rootBytes += file.Length;
                            extensionTotals.TryGetValue(extension, out var summary);
                            extensionTotals[extension] = (summary.Count + 1, summary.Bytes + file.Length);
                            var isExecutable = GameLoopExecutableNames.Contains(file.Name);
                            if (ConfigurationExtensions.Contains(extension) || isExecutable)
                            {
                                configurationFileCount++;
                                if (configurationFiles.Count < MaximumConfigurationFiles)
                                {
                                    configurationFiles.Add(new GameFileScanFile(
                                        isExecutable ? "GameLoop uygulaması" : "Ayar/kayıt adayı",
                                        root.Label,
                                        relativePath,
                                        file.Length,
                                        file.LastWriteTimeUtc,
                                        isExecutable ? FileVersionInfo.GetVersionInfo(file.FullName).ProductVersion : null));
                                }
                            }

                            var largestFile = new GameFileScanFile(
                                "Büyük dosya", root.Label, relativePath, file.Length, file.LastWriteTimeUtc);
                            if (largestFiles.Count < MaximumLargestFiles)
                            {
                                largestFiles.Enqueue(largestFile, file.Length);
                            }
                            else if (largestFiles.TryPeek(out _, out var smallest) && file.Length > smallest)
                            {
                                largestFiles.Dequeue();
                                largestFiles.Enqueue(largestFile, file.Length);
                            }

                            if (totalFiles % 250 == 0)
                            {
                                progress?.Report(new GameFileScanProgress(root.Label, totalFiles));
                            }
                        }
                        catch (Exception exception) when (IsExpectedScanException(exception))
                        {
                            errors++;
                        }
                    }
                }
                catch (Exception exception) when (IsExpectedScanException(exception))
                {
                    errors++;
                }

                if (stopScanning)
                {
                    break;
                }
            }

            var status = errors > 0 ? "Kısmi; bazı öğeler okunamadı" : "Tarandı";
            if (errors > 0)
            {
                complete = false;
                stopReason ??= "Bazı klasörler veya dosyalar erişim hatası nedeniyle okunamadı.";
            }

            if (!complete && status == "Tarandı")
            {
                status = "Kısmi; tarama durduruldu";
            }

            rootResults.Add(new GameFileScanRootResult(root.Label, status, rootFileCount, rootBytes, errors));
            progress?.Report(new GameFileScanProgress(root.Label, totalFiles));
            if (stopScanning)
            {
                break;
            }
        }

        var extensions = extensionTotals
            .OrderByDescending(static item => item.Value.Bytes)
            .Select(static item => new GameFileScanExtension(item.Key, item.Value.Count, item.Value.Bytes))
            .ToArray();

        return new GameFileScanReport(
            scannedAt,
            complete,
            configurationFileCount > configurationFiles.Count,
            stopReason,
            totalFiles,
            totalBytes,
            rootResults,
            extensions,
            configurationFiles,
            largestFiles.UnorderedItems
                .Select(static item => item.Element)
                .OrderByDescending(static file => file.Bytes)
                .ToArray());
    }

    private static bool IsExpectedScanException(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or
            System.ComponentModel.Win32Exception or ArgumentException;
}
