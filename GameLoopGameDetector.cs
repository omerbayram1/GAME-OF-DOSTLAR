using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace PUBG_Performance_Toolkit;

internal sealed record InstalledPubgMobile(
    string Region, string PackageName, string DetectionSource);

internal sealed record GameLoopDetectionResult(
    bool GameLoopRunning,
    string? EmulatorDevice,
    InstalledPubgMobile? Game);

internal sealed class GameLoopGameDetector
{
    private static readonly string[] GameLoopProcesses =
    {
        "AndroidEmulatorEn", "AndroidEmulatorEx", "AndroidEmulator", "aow_exe",
        "AndroidProcess", "AppMarket", "GameLoop"
    };

    private static readonly Dictionary<string, string> PubgPackages =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["com.tencent.ig"] = "Global",
            ["com.tencent.iglite"] = "Global Lite",
            ["com.pubg.krmobile"] = "Korea",
            ["com.vng.pubgmobile"] = "Vietnam",
            ["com.rekoo.pubgm"] = "Taiwan",
            ["com.pubg.imobile"] = "India"
        };

    public async Task<GameLoopDetectionResult> DetectAsync(
        CancellationToken cancellationToken = default)
    {
        Process[] processes = Process.GetProcesses();
        bool gameLoopRunning = false;
        foreach (Process process in processes)
        {
            try
            {
                if (GameLoopProcesses.Contains(process.ProcessName,
                        StringComparer.OrdinalIgnoreCase))
                    gameLoopRunning = true;
            }
            catch (InvalidOperationException)
            {
            }
            catch (Win32Exception)
            {
            }
            finally
            {
                process.Dispose();
            }
        }

        if (!gameLoopRunning)
            return new GameLoopDetectionResult(
                false, null, FindOfflineInstalledGame());

        foreach (string adbPath in FindAdbPaths())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                string devicesOutput = await RunAdbAsync(
                    adbPath, cancellationToken, "devices");
                string[] devices = devicesOutput
                    .Split(new[] { "\r\n", "\n" },
                        StringSplitOptions.RemoveEmptyEntries)
                    .Skip(1)
                    .Where(line => line.EndsWith("\tdevice",
                        StringComparison.Ordinal))
                    .Select(line => line.Split('\t')[0])
                    .Take(4)
                    .ToArray();

                foreach (string device in devices)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string packages = await RunAdbAsync(
                        adbPath, cancellationToken,
                        "-s", device, "shell", "pm", "list", "packages");

                    foreach (string packageLine in packages.Split(
                                 new[] { "\r\n", "\n" },
                                 StringSplitOptions.RemoveEmptyEntries))
                    {
                        const string prefix = "package:";
                        if (!packageLine.StartsWith(prefix,
                                StringComparison.Ordinal))
                            continue;

                        string packageName = packageLine[prefix.Length..].Trim();
                        if (PubgPackages.TryGetValue(packageName,
                                out string? region))
                        {
                            return new GameLoopDetectionResult(
                                true, device,
                                new InstalledPubgMobile(
                                    region, packageName,
                                    "GameLoop Android paket listesi"));
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException
                                       or InvalidOperationException
                                       or System.ComponentModel.Win32Exception
                                       or TimeoutException)
            {
                // Continue to other known GameLoop ADB locations.
            }
        }

        return new GameLoopDetectionResult(
            true, null, FindOfflineInstalledGame());
    }

    private static InstalledPubgMobile? FindOfflineInstalledGame()
    {
        foreach (RegistryHive hive in new[]
                 {
                     RegistryHive.LocalMachine,
                     RegistryHive.CurrentUser
                 })
        {
            foreach (RegistryView view in new[]
                     {
                         RegistryView.Registry64,
                         RegistryView.Registry32
                     })
            {
                try
                {
                    using RegistryKey baseKey =
                        RegistryKey.OpenBaseKey(hive, view);
                    foreach ((string packageName, string region)
                             in PubgPackages)
                    {
                        using RegistryKey? appKey = baseKey.OpenSubKey(
                            $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{packageName}");
                        if (appKey is not null
                            && (appKey.GetValue("DisplayName") is not null
                                || appKey.GetValue("UninstallString") is not null))
                        {
                            return new InstalledPubgMobile(
                                region, packageName,
                                "Windows/GameLoop kaldırma kaydı");
                        }
                    }

                    foreach (string uiPath in GetRegisteredUiPaths(baseKey))
                    {
                        foreach ((string packageName, string region)
                                 in PubgPackages)
                        {
                            string iconPath = Path.Combine(
                                uiPath, "Icons", packageName, "Game.Ico");
                            if (File.Exists(iconPath))
                            {
                                return new InstalledPubgMobile(
                                    region, packageName,
                                    "GameLoop simge önbelleği (oyun kapalı; kayıt eski olabilir)");
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is System.Security.SecurityException
                                           or UnauthorizedAccessException
                                           or IOException)
                {
                    // Keep checking other registry views and known markers.
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> GetRegisteredUiPaths(
        RegistryKey baseKey)
    {
        foreach (string subKeyPath in new[]
                 {
                     @"SOFTWARE\Tencent\MobileGamePC\UI",
                     @"SOFTWARE\WOW6432Node\Tencent\MobileGamePC\UI"
                 })
        {
            using RegistryKey? uiKey = baseKey.OpenSubKey(subKeyPath);
            string? installPath = uiKey?.GetValue("InstallPath")?.ToString();
            if (!string.IsNullOrWhiteSpace(installPath)
                && Directory.Exists(installPath))
                yield return installPath;
        }
    }

    private static IEnumerable<string> FindAdbPaths()
    {
        var candidates = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        var installDirectories = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        string programFiles = Environment.GetFolderPath(
            Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(
            Environment.SpecialFolder.ProgramFilesX86);

        foreach (string baseDirectory in new[]
                 {
                     programFiles,
                     programFilesX86,
                     Environment.GetFolderPath(
                         Environment.SpecialFolder.CommonApplicationData)
                 }.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            installDirectories.Add(Path.Combine(
                baseDirectory, "TxGameAssistant"));
            installDirectories.Add(Path.Combine(
                baseDirectory, "Tencent", "TxGameAssistant"));
            installDirectories.Add(Path.Combine(baseDirectory, "GameLoop"));
        }

        foreach (RegistryView view in new[]
                 {
                     RegistryView.Registry64,
                     RegistryView.Registry32
                 })
        {
            try
            {
                using RegistryKey baseKey = RegistryKey.OpenBaseKey(
                    RegistryHive.LocalMachine, view);
                foreach (string uiPath in GetRegisteredUiPaths(baseKey))
                    installDirectories.Add(uiPath);

                using RegistryKey? uninstallKey = baseKey.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstallKey is null)
                    continue;

                foreach (string subKeyName in uninstallKey.GetSubKeyNames())
                {
                    using RegistryKey? appKey =
                        uninstallKey.OpenSubKey(subKeyName);
                    if (appKey is null)
                        continue;

                    string displayName =
                        appKey.GetValue("DisplayName")?.ToString() ?? "";
                    if (!displayName.Contains("GameLoop",
                            StringComparison.OrdinalIgnoreCase)
                        && !displayName.Contains("TxGameAssistant",
                            StringComparison.OrdinalIgnoreCase))
                        continue;

                    string installLocation =
                        appKey.GetValue("InstallLocation")?.ToString() ?? "";
                    if (!string.IsNullOrWhiteSpace(installLocation))
                        installDirectories.Add(installLocation);

                    string displayIcon =
                        appKey.GetValue("DisplayIcon")?.ToString() ?? "";
                    string iconPath = displayIcon.Split(',')[0].Trim('"');
                    if (File.Exists(iconPath))
                        installDirectories.Add(
                            Path.GetDirectoryName(iconPath)!);
                }
            }
            catch (System.Security.SecurityException)
            {
                // Registry view may be inaccessible for a standard user.
            }
            catch (UnauthorizedAccessException)
            {
                // Registry view may be inaccessible for a standard user.
            }
        }

        foreach (string directory in installDirectories)
        {
            AddIfExists(candidates, Path.Combine(directory, "adb.exe"));
            AddIfExists(candidates, Path.Combine(directory, "ui", "adb.exe"));

            string? parent = Directory.GetParent(directory)?.FullName;
            if (parent is not null)
            {
                AddIfExists(candidates, Path.Combine(parent, "adb.exe"));
                AddIfExists(candidates, Path.Combine(parent, "ui", "adb.exe"));
            }
        }

        return candidates;
    }

    private static void AddIfExists(
        ISet<string> candidates, string candidate)
    {
        if (File.Exists(candidate))
            candidates.Add(candidate);
    }

    private static async Task<string> RunAdbAsync(
        string adbPath,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = adbPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException(
                "GameLoop ADB işlemi başlatılamadı.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));

        Task<string> outputTask = process.StandardOutput.ReadToEndAsync(
            timeout.Token);
        Task<string> errorTask = process.StandardError.ReadToEndAsync(
            timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            string output = await outputTask;
            string error = await errorTask;
            if (process.ExitCode != 0)
                throw new IOException(
                    $"GameLoop ADB komutu başarısız oldu: {error.Trim()}");
            return output;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            throw new TimeoutException("GameLoop ADB zaman aşımına uğradı.");
        }
        catch
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            throw;
        }
    }
}
