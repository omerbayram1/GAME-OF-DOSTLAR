using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PUBG_Performance_Toolkit;

internal sealed record RequestedGameProfile(int Width, int Height, int Dpi, int GraphicsQuality, int Fps);
internal sealed record AndroidGameSample(
    DateTime CapturedAtUtc, AndroidDisplayState? Display, bool? PubgProcessRunning);
internal sealed record AndroidGameReport(
    DateTime CapturedAtUtc, string Package, string? VersionName, long? VersionCode,
    RequestedGameProfile RequestedProfile, PerformanceSnapshot SystemPerformance,
    IReadOnlyList<AndroidGameSample> Samples, IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Unmeasured);
internal sealed record AndroidGameDiagnosticResult(string Path, AndroidGameReport Report);

internal sealed class AndroidGameDiagnostics
{
    private static readonly string[] Unmeasured =
        ["PUBG internal resolution", "PUBG graphics quality", "PUBG FPS",
         "GPU utilization", "temperatures"];
    private readonly AndroidDisplayService _display;
    private readonly Func<AndroidDisplayTarget, CancellationToken, string[], Task<string>> _run;
    private readonly Func<CancellationToken, Task> _wait;
    private readonly string _reportDirectory;

    public AndroidGameDiagnostics(AndroidDisplayService display,
        Func<AndroidDisplayTarget, CancellationToken, string[], Task<string>> run,
        Func<CancellationToken, Task> wait, string reportDirectory)
    {
        _display = display;
        _run = run;
        _wait = wait;
        _reportDirectory = reportDirectory;
    }

    public static AndroidGameDiagnostics Create()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
            throw new InvalidOperationException("PUBG analiz raporu klasörü belirlenemedi.");
        return new AndroidGameDiagnostics(AndroidDisplayService.Create(),
            (target, token, arguments) => GameLoopGameDetector.RunAdbAsync(
                target.AdbPath, token, new[] { "-s", target.Serial }.Concat(arguments).ToArray()),
            token => Task.Delay(TimeSpan.FromSeconds(2), token),
            Path.Combine(localAppData, "PUBGPerformanceToolkit", "PubgDiagnostics"));
    }

    public async Task<AndroidGameDiagnosticResult> CaptureAsync(AndroidDisplayTarget target,
        RequestedGameProfile profile, Func<PerformanceSnapshot> performance, CancellationToken token)
    {
        await _display.VerifyTargetAsync(target, token);
        var warnings = new List<string>();
        string? versionName = null;
        long? versionCode = null;
        try
        {
            string package = await _run(target, token, ["shell", "dumpsys", "package", "com.tencent.ig"]);
            (versionName, versionCode) = ParseVersion(package);
            if (versionName is null && versionCode is null)
                warnings.Add("PUBG paket sürümü okunamadı.");
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            warnings.Add($"PUBG paket sürümü okunamadı ({ex.GetType().Name}).");
        }

        bool? processSeen = null;
        for (int attempt = 0; attempt < 15; attempt++)
        {
            try
            {
                string processes = await _run(target, token, ["shell", "ps", "-A"]);
                processSeen = IsPubgRunning(processes);
            }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                warnings.Add($"PUBG süreci beklenirken okunamadı ({ex.GetType().Name}).");
                break;
            }
            if (processSeen == true)
                break;
            if (attempt < 14)
                await _wait(token);
        }
        if (processSeen == false)
            warnings.Add("PUBG ana süreci bekleme süresinde algılanmadı.");

        var samples = new List<AndroidGameSample>();
        for (int i = 0; i < 3; i++)
        {
            try { await _display.VerifyTargetAsync(target, token); }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                warnings.Add($"Android cihazı {i + 1}. örnekte doğrulanamadı ({ex.GetType().Name}).");
                break;
            }
            AndroidDisplayState? display = null;
            bool? running = null;
            try { display = await _display.ReadStateAsync(target, token); }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                warnings.Add($"Android ekran örneği {i + 1} okunamadı ({ex.GetType().Name}).");
            }
            try
            {
                string processes = await _run(target, token, ["shell", "ps", "-A"]);
                running = IsPubgRunning(processes);
            }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                warnings.Add($"PUBG süreç örneği {i + 1} okunamadı ({ex.GetType().Name}).");
            }
            samples.Add(new AndroidGameSample(DateTime.UtcNow, display, running));
            if (i < 2)
                await _wait(token);
        }

        var report = new AndroidGameReport(DateTime.UtcNow, "com.tencent.ig",
            versionName, versionCode, profile, performance(), samples, warnings, Unmeasured);
        return Save(report);
    }

    public AndroidGameDiagnosticResult SaveFailure(
        RequestedGameProfile profile, PerformanceSnapshot performance, string reason) =>
        Save(new AndroidGameReport(DateTime.UtcNow, "com.tencent.ig", null, null,
            profile, performance, Array.Empty<AndroidGameSample>(), [reason], Unmeasured));

    private AndroidGameDiagnosticResult Save(AndroidGameReport report)
    {
        Directory.CreateDirectory(_reportDirectory);
        string path = Path.Combine(_reportDirectory,
            $"pubg-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}.json");
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(output, report, new JsonSerializerOptions { WriteIndented = true });
        output.Flush(flushToDisk: true);
        return new AndroidGameDiagnosticResult(path, report);
    }

    internal static (string? Name, long? Code) ParseVersion(string output)
    {
        Match name = Regex.Match(output, @"(?:^|\s)versionName=([^\s]{1,100})(?=\s|$)");
        Match code = Regex.Match(output, @"(?:^|\s)versionCode=([0-9]+)(?=\s|$)");
        return (name.Success ? name.Groups[1].Value : null,
            code.Success && long.TryParse(code.Groups[1].Value, out long value) ? value : null);
    }

    internal static bool IsPubgRunning(string output)
    {
        string[] lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
            throw new InvalidDataException("Android süreç listesi boş.");
        string[] header = lines[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int nameIndex = Array.FindIndex(header, field =>
            field.Equals("NAME", StringComparison.OrdinalIgnoreCase)
            || field.Equals("CMD", StringComparison.OrdinalIgnoreCase)
            || field.Equals("COMMAND", StringComparison.OrdinalIgnoreCase));
        if (!header.Contains("PID", StringComparer.OrdinalIgnoreCase) || nameIndex < 0)
            throw new InvalidDataException("Android süreç listesi biçimi tanınmıyor.");
        return lines.Skip(1).Any(line =>
        {
            string[] fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return fields.Length > nameIndex && fields[nameIndex] == "com.tencent.ig";
        });
    }

    private static bool IsReadFailure(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException
            or InvalidOperationException or System.ComponentModel.Win32Exception
            or System.Security.SecurityException;
}
