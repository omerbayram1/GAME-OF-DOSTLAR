using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PUBG_Performance_Toolkit;

internal sealed record AndroidDisplayTarget(string AdbPath, string Serial, string Fingerprint);
internal sealed record AndroidDisplayBackup(
    string Serial, string Fingerprint, string? OverrideSize, int? OverrideDensity);
internal sealed record AndroidDisplayState(
    string PhysicalSize, string? OverrideSize, int PhysicalDensity, int? OverrideDensity)
{
    public string EffectiveSize => OverrideSize ?? PhysicalSize;
    public int EffectiveDensity => OverrideDensity ?? PhysicalDensity;
}

internal sealed class AndroidDisplayTargetNotFoundException : InvalidOperationException
{
    public AndroidDisplayTargetNotFoundException() : base(
        "PUBG Global içeren bağlı sanal Android bulunamadı. GameLoop'u açıp ADB bağlantısını kontrol edin.")
    {
    }
}

internal sealed class AndroidDisplayService
{
    private readonly Func<AndroidDisplayTarget, CancellationToken, string[], Task<string>> _run;
    private readonly string _backupDirectory;

    public AndroidDisplayService(string backupDirectory,
        Func<AndroidDisplayTarget, CancellationToken, string[], Task<string>> run)
    {
        _backupDirectory = backupDirectory;
        _run = run;
    }

    public static AndroidDisplayService Create() => new(
        GetBackupDirectory(),
        (target, token, arguments) => GameLoopGameDetector.RunAdbAsync(
            target.AdbPath, token, new[] { "-s", target.Serial }.Concat(arguments).ToArray()));

    private static string GetBackupDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
            throw new InvalidOperationException("Android ekran yedeği klasörü belirlenemedi.");
        return Path.Combine(localAppData, "PUBGPerformanceToolkit", "AndroidDisplayBackups");
    }

    public static async Task<AndroidDisplayTarget> FindTargetAsync(CancellationToken token)
    {
        var targets = new System.Collections.Generic.Dictionary<string, AndroidDisplayTarget>(
            StringComparer.Ordinal);
        foreach (string adbPath in GameLoopGameDetector.FindAdbPaths().Take(6))
        {
            string devices = await GameLoopGameDetector.RunAdbAsync(adbPath, token, "devices");
            if (!GameLoopGameDetector.IsGameLoopAdbServer(adbPath))
                continue;
            foreach (string serial in GameLoopGameDetector.ParseAdbDevices(devices).Devices)
            {
                string qemu = await GameLoopGameDetector.RunAdbAsync(
                    adbPath, token, "-s", serial, "shell", "getprop", "ro.kernel.qemu");
                if (!GameLoopGameDetector.IsVirtualAndroid(qemu))
                    continue;
                string packages = await GameLoopGameDetector.RunAdbAsync(
                    adbPath, token, "-s", serial, "shell", "pm", "list", "packages", "com.tencent.ig");
                if (!packages.Split('\n').Any(line =>
                        string.Equals(line.Trim(), "package:com.tencent.ig", StringComparison.Ordinal)))
                    continue;
                string fingerprint = (await GameLoopGameDetector.RunAdbAsync(
                    adbPath, token, "-s", serial, "shell", "getprop", "ro.build.fingerprint")).Trim();
                if (string.IsNullOrWhiteSpace(fingerprint))
                    throw new InvalidOperationException("Android cihaz kimliği okunamadı.");
                targets.TryAdd(serial, new AndroidDisplayTarget(adbPath, serial, fingerprint));
            }
        }

        return targets.Count switch
        {
            1 => targets.Values.Single(),
            0 => throw new AndroidDisplayTargetNotFoundException(),
            _ => throw new InvalidOperationException(
                "Birden fazla sanal PUBG cihazı bulundu; yanlış cihaza yazmamak için işlem durduruldu.")
        };
    }

    public async Task<string> ApplyAsync(AndroidDisplayTarget target, int width, int height,
        int density, CancellationToken token)
    {
        if (width is < 320 or > 7680 || height is < 240 or > 4320
            || density is < 72 or > 1000)
            throw new ArgumentOutOfRangeException(nameof(width), "Ekran değerleri desteklenen aralığın dışında.");
        await VerifyTargetAsync(target, token);
        AndroidDisplayState original = await ReadStateAsync(target, token);
        var backup = new AndroidDisplayBackup(
            target.Serial, target.Fingerprint, original.OverrideSize, original.OverrideDensity);
        string backupPath = SaveBackup(backup);
        string requestedSize = FormattableString.Invariant($"{width}x{height}");

        try
        {
            await _run(target, token, ["shell", "wm", "size", requestedSize]);
            await _run(target, token, ["shell", "wm", "density", density.ToString(CultureInfo.InvariantCulture)]);
            AndroidDisplayState actual = await ReadStateAsync(target, token);
            if (actual.EffectiveSize != requestedSize || actual.EffectiveDensity != density)
                throw new InvalidOperationException("Android ekran değerleri doğrulanamadı.");
        }
        catch (Exception applyError)
        {
            try
            {
                await VerifyTargetAsync(target, CancellationToken.None);
                await RestoreStateAsync(target, backup, CancellationToken.None);
            }
            catch (Exception rollbackError)
            {
                throw new AggregateException(
                    $"Ekran uygulanamadı ve geri alma doğrulanamadı. Yedek: {backupPath}",
                    applyError, rollbackError);
            }
            throw new InvalidOperationException(
                $"Ekran uygulanamadı; önceki değerler geri yüklendi. Yedek: {backupPath}", applyError);
        }
        return backupPath;
    }

    public async Task RestoreAsync(AndroidDisplayTarget target, string path, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > 65536)
            throw new InvalidDataException("Android ekran yedeği çok büyük.");
        using JsonDocument document = JsonDocument.Parse(stream);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Android ekran yedeği geçersiz.");
        string[] names = document.RootElement.EnumerateObject().Select(property => property.Name).ToArray();
        string[] expected = ["Serial", "Fingerprint", "OverrideSize", "OverrideDensity"];
        if (names.Length != expected.Length
            || names.Distinct(StringComparer.Ordinal).Count() != expected.Length
            || expected.Any(name => !names.Contains(name, StringComparer.Ordinal)))
            throw new InvalidDataException("Android ekran yedeği eksik veya geçersiz.");
        AndroidDisplayBackup backup = document.RootElement.Deserialize<AndroidDisplayBackup>()
            ?? throw new InvalidDataException("Android ekran yedeği boş veya geçersiz.");
        if (backup.Serial != target.Serial || backup.Fingerprint != target.Fingerprint)
            throw new InvalidOperationException("Yedek, bağlı Android cihazına ait değil.");
        ValidateBackup(backup);
        await VerifyTargetAsync(target, token);
        AndroidDisplayState previous = await ReadStateAsync(target, token);
        var rollback = new AndroidDisplayBackup(
            target.Serial, target.Fingerprint, previous.OverrideSize, previous.OverrideDensity);
        string rollbackPath = SaveBackup(rollback);
        try
        {
            await RestoreStateAsync(target, backup, token);
        }
        catch (Exception restoreError)
        {
            try
            {
                await VerifyTargetAsync(target, CancellationToken.None);
                await RestoreStateAsync(target, rollback, CancellationToken.None);
            }
            catch (Exception rollbackError)
            {
                throw new AggregateException(
                    $"Ekran yedeği geri yüklenemedi ve geri alma doğrulanamadı. Mevcut durum yedeği: {rollbackPath}",
                    restoreError, rollbackError);
            }
            throw new InvalidOperationException(
                $"Ekran yedeği geri yüklenemedi; önceki durum geri alındı. Yedek: {rollbackPath}",
                restoreError);
        }
    }

    private async Task RestoreStateAsync(AndroidDisplayTarget target, AndroidDisplayBackup backup,
        CancellationToken token)
    {
        await _run(target, token, ["shell", "wm", "size", backup.OverrideSize ?? "reset"]);
        await _run(target, token, ["shell", "wm", "density",
            backup.OverrideDensity?.ToString(CultureInfo.InvariantCulture) ?? "reset"]);
        AndroidDisplayState state = await ReadStateAsync(target, token);
        if (state.OverrideSize != backup.OverrideSize || state.OverrideDensity != backup.OverrideDensity)
            throw new InvalidOperationException("Android ekran yedeği geri yüklenirken doğrulanamadı.");
    }

    internal async Task VerifyTargetAsync(AndroidDisplayTarget target, CancellationToken token)
    {
        string qemu = await _run(target, token, ["shell", "getprop", "ro.kernel.qemu"]);
        string fingerprint = (await _run(target, token, ["shell", "getprop", "ro.build.fingerprint"])).Trim();
        if (!GameLoopGameDetector.IsVirtualAndroid(qemu) || fingerprint != target.Fingerprint)
            throw new InvalidOperationException("Bağlı sanal Android cihazı değişti veya doğrulanamadı.");
    }

    internal async Task<AndroidDisplayState> ReadStateAsync(AndroidDisplayTarget target, CancellationToken token)
    {
        string size = await _run(target, token, ["shell", "wm", "size"]);
        string density = await _run(target, token, ["shell", "wm", "density"]);
        return ParseState(size, density);
    }

    internal static AndroidDisplayState ParseState(string size, string density)
    {
        ValidateLines(size, "Physical size", "Override size");
        ValidateLines(density, "Physical density", "Override density");
        string physicalSize = ReadValue(size, "Physical size", @"[0-9]+x[0-9]+", required: true)!;
        string? overrideSize = ReadValue(size, "Override size", @"[0-9]+x[0-9]+", required: false);
        int physicalDensity = ParseDensity(ReadValue(density, "Physical density", @"[0-9]+", true)!);
        string? overrideDensity = ReadValue(density, "Override density", @"[0-9]+", false);
        if (!IsValidSize(physicalSize) || (overrideSize is not null && !IsValidSize(overrideSize)))
            throw new InvalidDataException("Android ekran boyutu geçersiz.");
        return new AndroidDisplayState(physicalSize, overrideSize, physicalDensity,
            overrideDensity is null ? null : ParseDensity(overrideDensity));
    }

    private static void ValidateLines(string output, string physical, string overridden)
    {
        foreach (string line in output.Split('\n').Select(value => value.Trim()).Where(value => value.Length > 0))
        {
            if (!line.StartsWith(physical + ":", StringComparison.OrdinalIgnoreCase)
                && !line.StartsWith(overridden + ":", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Android ekran yanıtı tanınmıyor.");
        }
    }

    private static string? ReadValue(string output, string label, string pattern, bool required)
    {
        string[] lines = output.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith(label + ":", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (lines.Length == 0 && !required)
            return null;
        if (lines.Length != 1)
            throw new InvalidDataException($"Android ekran yanıtı geçersiz: {label}.");
        string value = lines[0][(label.Length + 1)..].Trim();
        if (!Regex.IsMatch(value, $"\\A{pattern}\\z", RegexOptions.CultureInvariant))
            throw new InvalidDataException($"Android ekran yanıtı geçersiz: {label}.");
        return value;
    }

    private static bool IsValidSize(string value)
    {
        string[] parts = value.Split('x');
        return parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int width)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int height)
            && width is > 0 and <= 16384 && height is > 0 and <= 16384;
    }

    private static int ParseDensity(string value)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int density)
            || density is <= 0 or > 2000)
            throw new InvalidDataException("Android DPI değeri geçersiz.");
        return density;
    }

    private static void ValidateBackup(AndroidDisplayBackup backup)
    {
        if (string.IsNullOrWhiteSpace(backup.Serial) || string.IsNullOrWhiteSpace(backup.Fingerprint)
            || (backup.OverrideSize is not null && !IsValidSize(backup.OverrideSize))
            || (backup.OverrideDensity is not null && backup.OverrideDensity is <= 0 or > 2000))
            throw new InvalidDataException("Android ekran yedeği geçersiz.");
    }

    private string SaveBackup(AndroidDisplayBackup backup)
    {
        Directory.CreateDirectory(_backupDirectory);
        string path = Path.Combine(_backupDirectory,
            $"display-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}.json");
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, backup);
        stream.Flush(flushToDisk: true);
        return path;
    }
}
