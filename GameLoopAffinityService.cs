using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace PUBG_Performance_Toolkit;

internal sealed record AffinityResult(int Applied, IReadOnlyList<string> Failures);

internal sealed class GameLoopAffinityService
{
    private static readonly string[] ProcessNames =
    {
        "GameLoop", "AndroidEmulatorEn", "AndroidEmulatorEx",
        "AndroidEmulator", "AndroidProcess", "aow_exe"
    };

    private readonly Dictionary<(int Id, long Start), ulong> _originalMasks = new();

    [DllImport("kernel32.dll")]
    private static extern ushort GetActiveProcessorGroupCount();

    public AffinityResult Apply(int count, IReadOnlyList<string> installPaths)
    {
        if (count < 1 || count > 64)
            throw new ArgumentOutOfRangeException(nameof(count), "İşlemci sayısı 1 ile 64 arasında olmalı.");
        if (GetActiveProcessorGroupCount() != 1)
            throw new NotSupportedException(
                "Birden fazla işlemci grubu bulunan bilgisayarlarda çekirdek seçimi desteklenmiyor.");

        string[] roots = installPaths.Select(GetInstallRoot).Distinct(
            StringComparer.OrdinalIgnoreCase).ToArray();
        if (roots.Length == 0)
            throw new InvalidOperationException(
                "GameLoop kurulum yolu bulunamadı; işlem yolu doğrulanamıyor.");

        var failures = new List<string>();
        var seen = new HashSet<(int Id, long Start)>();
        int applied = 0;
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                string name = "";
                try
                {
                    name = process.ProcessName;
                    if (!ProcessNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                        continue;
                    string path = process.MainModule?.FileName
                        ?? throw new InvalidOperationException("İşlem yolu okunamadı.");
                    if (!roots.Any(root => IsInside(root, path)))
                        continue;

                    var key = (process.Id, process.StartTime.ToUniversalTime().Ticks);
                    seen.Add(key);
                    if (!_originalMasks.TryGetValue(key, out ulong original))
                    {
                        original = unchecked((ulong)process.ProcessorAffinity.ToInt64());
                        _originalMasks.Add(key, original);
                    }

                    ulong selected = SelectMask(original, count);
                    if (unchecked((ulong)process.ProcessorAffinity.ToInt64()) != selected)
                        process.ProcessorAffinity = new IntPtr(unchecked((long)selected));
                    if (unchecked((ulong)process.ProcessorAffinity.ToInt64()) != selected)
                        throw new InvalidOperationException("İşlemci ataması doğrulanamadı.");
                    applied++;
                }
                catch (Exception ex) when (ex is InvalidOperationException
                    or Win32Exception or NotSupportedException
                    or ArgumentException or UnauthorizedAccessException)
                {
                    failures.Add($"{name}: {ex.Message}");
                }
            }
        }

        foreach (var key in _originalMasks.Keys.Where(key => !seen.Contains(key)).ToArray())
            _originalMasks.Remove(key);
        return new AffinityResult(applied, failures);
    }

    internal static ulong SelectMask(ulong available, int count)
    {
        if (count < 1 || count > 64)
            throw new ArgumentOutOfRangeException(nameof(count));
        ulong selected = 0;
        for (int bit = 0; bit < 64 && count > 0; bit++)
        {
            ulong mask = 1UL << bit;
            if ((available & mask) == 0)
                continue;
            selected |= mask;
            count--;
        }
        if (count != 0)
            throw new InvalidOperationException(
                "İşlemin kullanılabilir mantıksal işlemci sayısı seçilenden az. Gerekirse GameLoop'u yeniden başlatın.");
        return selected;
    }

    private static string GetInstallRoot(string path)
    {
        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (string.Equals(fullPath, Path.GetPathRoot(fullPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Sürücü kökü GameLoop kurulum yolu olarak kullanılamaz.");
        string name = Path.GetFileName(fullPath);
        if (name.Equals("ui", StringComparison.OrdinalIgnoreCase)
            || name.Equals("AppMarket", StringComparison.OrdinalIgnoreCase))
            return Directory.GetParent(fullPath)?.FullName ?? fullPath;
        return fullPath;
    }

    private static bool IsInside(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative)
            && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
