using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace PUBG_Performance_Toolkit;

internal static class PubgLauncherService
{
    private const string PackageName = "com.tencent.ig";

    internal static IReadOnlyList<string> FindCandidates(
        IEnumerable<string> installPaths)
    {
        var candidates = new List<string>();
        foreach (string installPath in installPaths.OrderBy(
                     path => path, StringComparer.OrdinalIgnoreCase))
        {
            string applicationPath = Path.Combine(installPath, "Application");
            if (Directory.Exists(applicationPath))
            {
                foreach (string directory in Directory.EnumerateDirectories(
                             applicationPath, "*", SearchOption.TopDirectoryOnly)
                             .Where(path => Version.TryParse(
                                 Path.GetFileName(path), out _))
                             .OrderByDescending(path => Version.Parse(
                                 Path.GetFileName(path)))
                             .Take(20))
                    AddIfExists(candidates, Path.Combine(directory, "GameLoopLauncher.exe"));

                AddIfExists(candidates, Path.Combine(applicationPath, "GameLoopLauncher.exe"));
            }

            AddIfExists(candidates, Path.Combine(installPath, "GameLoopLauncher.exe"));
            AddIfExists(candidates, Path.Combine(installPath, "AppMarket.exe"));
            AddIfExists(candidates, Path.Combine(installPath, "AppMarket", "AppMarket.exe"));
            AddIfExists(candidates, Path.Combine(installPath, "ui", "AppMarket.exe"));
        }

        return candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static bool IsSupportedLauncher(string path) =>
        File.Exists(path) &&
        (string.Equals(Path.GetFileName(path), "GameLoopLauncher.exe",
             StringComparison.OrdinalIgnoreCase)
         || string.Equals(Path.GetFileName(path), "AppMarket.exe",
             StringComparison.OrdinalIgnoreCase));

    internal static ProcessStartInfo CreateStartInfo(string path)
    {
        if (!IsSupportedLauncher(path))
            throw new InvalidOperationException(
                "Desteklenen GameLoopLauncher.exe veya AppMarket.exe seçilmedi.");

        var info = new ProcessStartInfo
        {
            FileName = path,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(path))!,
            UseShellExecute = true
        };
        if (string.Equals(Path.GetFileName(path), "GameLoopLauncher.exe",
                StringComparison.OrdinalIgnoreCase))
        {
            info.ArgumentList.Add("--from");
            info.ArgumentList.Add("2");
            info.ArgumentList.Add("--launch-pkg-name");
            info.ArgumentList.Add(PackageName);
            info.ArgumentList.Add("--launch-proc-name");
            info.ArgumentList.Add("GameLoopEmulator.exe");
        }
        else
        {
            info.ArgumentList.Add("-startpkg");
            info.ArgumentList.Add(PackageName);
            info.ArgumentList.Add("-from");
            info.ArgumentList.Add("DesktopLink");
        }
        return info;
    }

    private static void AddIfExists(ICollection<string> candidates, string path)
    {
        if (File.Exists(path))
            candidates.Add(path);
    }
}
