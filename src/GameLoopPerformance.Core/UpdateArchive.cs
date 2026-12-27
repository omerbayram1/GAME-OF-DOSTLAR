using System.IO.Compression;
using System.Security.Cryptography;

namespace GameLoopPerformance.Core;

public static class UpdateArchive
{
    private const long MaximumExecutableSize = 300L * 1024 * 1024;

    public static async Task ExtractVerifiedAsync(
        string archivePath,
        string expectedSha256,
        string destination,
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

        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count != 1 ||
            !string.Equals(archive.Entries[0].FullName, "GameLoopPerformance.exe", StringComparison.Ordinal) ||
            archive.Entries[0].Length <= 0 ||
            archive.Entries[0].Length > MaximumExecutableSize)
        {
            throw new InvalidDataException("Güncelleme paketi beklenen tek Windows uygulamasını içermiyor.");
        }

        await using var entry = archive.Entries[0].Open();
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        var buffer = new byte[81920];
        long length = 0;
        int read;
        while ((read = await entry.ReadAsync(buffer, cancellationToken)) > 0)
        {
            length += read;
            if (length > MaximumExecutableSize || length > archive.Entries[0].Length)
            {
                throw new InvalidDataException("Güncelleme dosyası boyut sınırını aşıyor.");
            }

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        if (length != archive.Entries[0].Length)
        {
            throw new InvalidDataException("Güncelleme dosyası eksik.");
        }
    }
}
