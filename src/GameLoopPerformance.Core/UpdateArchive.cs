using System.IO.Compression;
using System.Security.Cryptography;

namespace GameLoopPerformance.Core;

public static class UpdateArchive
{
    private const long MaximumFileSize = 300L * 1024 * 1024;
    private const long MaximumArchiveSize = 500L * 1024 * 1024;
    private const int MaximumEntryCount = 1000;

    public static async Task ExtractVerifiedAsync(
        string archivePath,
        string expectedSha256,
        string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        await using (var file = File.OpenRead(archivePath))
        {
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken));
            if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Güncelleme paketinin SHA-256 doğrulaması başarısız.");
            }
        }

        Directory.CreateDirectory(destinationDirectory);
        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count is < 1 or > MaximumEntryCount)
        {
            throw new InvalidDataException("Güncelleme paketi dosya sayısı sınırını aşıyor.");
        }

        var root = Path.GetFullPath(destinationDirectory);
        var hasExecutable = false;
        long totalSize = 0;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            var relativePath = entry.FullName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            if (relativePath.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Contains(".."))
            {
                throw new InvalidDataException("Güncelleme paketi güvenli olmayan bir yol içeriyor.");
            }

            var destination = Path.GetFullPath(Path.Combine(root, relativePath));
            if (!destination.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Güncelleme paketi hedef klasör dışında dosya içeriyor.");
            }

            if (entry.Length <= 0 || entry.Length > MaximumFileSize)
            {
                throw new InvalidDataException("Güncelleme paketi geçersiz dosya boyutu içeriyor.");
            }

            totalSize += entry.Length;
            if (totalSize > MaximumArchiveSize)
            {
                throw new InvalidDataException("Güncelleme paketi boyut sınırını aşıyor.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using var source = entry.Open();
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
            await source.CopyToAsync(output, cancellationToken);
            if (string.Equals(relativePath, "GameLoopPerformance.exe", StringComparison.OrdinalIgnoreCase))
            {
                hasExecutable = true;
            }
        }

        if (!hasExecutable)
        {
            throw new InvalidDataException("Güncelleme paketi GameLoopPerformance.exe içermiyor.");
        }
    }
}
