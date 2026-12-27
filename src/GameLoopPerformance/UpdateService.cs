using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using GameLoopPerformance.Core;

namespace GameLoopPerformance;

public sealed record AvailableUpdate(Version Version, Uri AssetApiUri, string Sha256);

public sealed class UpdateService
{
    private const long MaximumArchiveSize = 500L * 1024 * 1024;
    private const string ReleaseApi = "https://api.github.com/repos/omerbayram1/GAME-OF-DOSTLAR/releases";

    public async Task<AvailableUpdate?> CheckAsync(CancellationToken cancellationToken = default)
    {
        using var client = CreateClient();
        var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);
        var comparableCurrent = new Version(current.Major, current.Minor, Math.Max(current.Build, 0));
        Version? version = null;
        JsonElement release = default;
        for (var page = 1; ; page++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{ReleaseApi}?per_page=100&page={page}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await client.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var releases = document.RootElement;
            foreach (var candidate in releases.EnumerateArray())
            {
                if (!candidate.GetProperty("draft").GetBoolean() &&
                    !candidate.GetProperty("prerelease").GetBoolean() &&
                    UpdateReleaseTag.TryParse(candidate.GetProperty("tag_name").GetString(), out var parsed) &&
                    parsed is not null && parsed > comparableCurrent && (version is null || parsed > version))
                {
                    version = parsed;
                    release = candidate.Clone();
                }
            }

            if (releases.GetArrayLength() < 100)
            {
                break;
            }
        }

        if (version is null)
            return null;

        var expectedName = $"GameLoopPerformance-v{version}-win-x64.zip";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (!string.Equals(asset.GetProperty("name").GetString(), expectedName, StringComparison.Ordinal))
            {
                continue;
            }

            var digest = asset.GetProperty("digest").GetString();
            var assetUrl = asset.GetProperty("url").GetString();
            if (digest is null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ||
                digest.Length != 71 || !Uri.TryCreate(assetUrl, UriKind.Absolute, out var assetUri) ||
                assetUri.Scheme != Uri.UriSchemeHttps ||
                !string.Equals(assetUri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase) ||
                !assetUri.AbsolutePath.StartsWith("/repos/omerbayram1/GAME-OF-DOSTLAR/releases/assets/", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Sürüm dosyasının adresi veya SHA-256 özeti geçersiz.");
            }

            return new AvailableUpdate(version, assetUri, digest[7..]);
        }

        throw new InvalidDataException("Bu sürüm için Windows x64 güncelleme paketi bulunamadı.");
    }

    public async Task<string> DownloadAsync(
        AvailableUpdate update,
        CancellationToken cancellationToken = default)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"GameLoopPerformance-update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var archivePath = Path.Combine(folder, "update.zip");
        var packageDirectory = Path.Combine(folder, "package");
        try
        {
            using var client = CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, update.AssetApiUri);
            request.Headers.Accept.ParseAdd("application/octet-stream");
            using var initial = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (IsRedirect(initial.StatusCode))
            {
                var location = initial.Headers.Location
                    ?? throw new InvalidDataException("Güncelleme indirme yönlendirmesi eksik.");
                await DownloadRedirectedAsync(client, location, archivePath, cancellationToken);
            }
            else
            {
                initial.EnsureSuccessStatusCode();
                await SaveArchiveAsync(initial, archivePath, cancellationToken);
            }

            await UpdateArchive.ExtractVerifiedAsync(archivePath, update.Sha256, packageDirectory, cancellationToken);
            return packageDirectory;
        }
        catch
        {
            Directory.Delete(folder, recursive: true);
            throw;
        }
    }

    public static void StartWorker(string downloadedPackageDirectory)
    {
        var target = Environment.ProcessPath ?? throw new InvalidOperationException("Çalışan uygulamanın yolu bulunamadı.");
        var downloadedExecutable = Path.Combine(downloadedPackageDirectory, "GameLoopPerformance.exe");
        if (!File.Exists(downloadedExecutable))
        {
            throw new InvalidOperationException("Güncelleme paketi içinde GameLoopPerformance.exe bulunamadı.");
        }

        using var current = Process.GetCurrentProcess();
        var startInfo = new ProcessStartInfo(downloadedExecutable) { UseShellExecute = false };
        startInfo.ArgumentList.Add("--update-worker");
        startInfo.ArgumentList.Add(current.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add(current.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add(target);
        startInfo.ArgumentList.Add(downloadedPackageDirectory);
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Güncelleme yardımcısı başlatılamadı.");
    }

    public static async Task RunWorkerAsync(string[] args)
    {
        if (args.Length != 5 ||
            !int.TryParse(args[1], out var processId) ||
            !long.TryParse(args[2], out var startedTicks))
        {
            throw new InvalidDataException("Güncelleme yardımcısı parametreleri geçersiz.");
        }

        var targetExecutable = Path.GetFullPath(args[3]);
        var downloadedDirectory = Path.GetFullPath(args[4]);
        var downloadedExecutable = Path.Combine(downloadedDirectory, "GameLoopPerformance.exe");
        if (!string.Equals(Path.GetFileName(targetExecutable), "GameLoopPerformance.exe", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(downloadedExecutable))
        {
            throw new InvalidDataException("Güncelleme dosya yolları geçersiz.");
        }

        try
        {
            using var parent = Process.GetProcessById(processId);
            if (parent.StartTime.ToUniversalTime().Ticks == startedTicks)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                await parent.WaitForExitAsync(timeout.Token);
            }
        }
        catch (ArgumentException)
        {
            // The parent has already exited.
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("Uygulama kapanmadığı için güncelleme uygulanmadı.");
        }

        var targetDirectory = Path.GetDirectoryName(targetExecutable)
            ?? throw new InvalidOperationException("Hedef uygulama klasörü bulunamadı.");
        var backupDirectory = Path.Combine(downloadedDirectory, "previous");
        Directory.CreateDirectory(backupDirectory);
        try
        {
            var replaced = new List<string>();
            foreach (var downloadedFile in Directory.EnumerateFiles(downloadedDirectory, "*", SearchOption.AllDirectories))
            {
                if (downloadedFile.StartsWith(backupDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var relative = Path.GetRelativePath(downloadedDirectory, downloadedFile);
                var targetFile = Path.Combine(targetDirectory, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
                if (File.Exists(targetFile))
                {
                    var backupFile = Path.Combine(backupDirectory, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(backupFile)!);
                    File.Copy(targetFile, backupFile, overwrite: false);
                }

                File.Copy(downloadedFile, targetFile, overwrite: true);
                replaced.Add(relative);
            }

            try
            {
                using var restarted = Process.Start(new ProcessStartInfo(targetExecutable)
                {
                    UseShellExecute = true,
                    WorkingDirectory = targetDirectory
                }) ?? throw new InvalidOperationException("Güncellenmiş uygulama başlatılamadı.");
            }
            catch
            {
                foreach (var relative in replaced)
                {
                    var targetFile = Path.Combine(targetDirectory, relative);
                    var backupFile = Path.Combine(backupDirectory, relative);
                    if (File.Exists(backupFile))
                    {
                        File.Copy(backupFile, targetFile, overwrite: true);
                    }
                }
                throw;
            }
        }
        finally
        {
            // Downloaded package cleanup is handled by the OS temporary-directory lifetime.
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromMinutes(5)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("GameLoopPerformance-Updater/1.0");
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    private static bool IsRedirect(HttpStatusCode code) =>
        code is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static async Task DownloadRedirectedAsync(
        HttpClient client,
        Uri location,
        string path,
        CancellationToken cancellationToken)
    {
        for (var redirects = 0; redirects < 5; redirects++)
        {
            if (!location.IsAbsoluteUri || location.Scheme != Uri.UriSchemeHttps ||
                !(location.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
                  location.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidDataException("Güncelleme yönlendirmesi güvenilir bir GitHub adresine ait değil.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, location);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (IsRedirect(response.StatusCode))
            {
                location = response.Headers.Location ?? throw new InvalidDataException("Güncelleme yönlendirmesi eksik.");
                continue;
            }

            response.EnsureSuccessStatusCode();
            await SaveArchiveAsync(response, path, cancellationToken);
            return;
        }

        throw new InvalidDataException("Çok fazla güncelleme yönlendirmesi alındı.");
    }

    private static async Task SaveArchiveAsync(HttpResponseMessage response, string path, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength > MaximumArchiveSize)
        {
            throw new InvalidDataException("Güncelleme paketi boyut sınırını aşıyor.");
        }

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        var buffer = new byte[81920];
        long length = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            length += read;
            if (length > MaximumArchiveSize)
            {
                throw new InvalidDataException("Güncelleme paketi boyut sınırını aşıyor.");
            }

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }
}
