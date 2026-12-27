using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using GameLoopPerformance.Core;

namespace GameLoopPerformance;

internal sealed class GameLoopAffinityService
{
    private static readonly HashSet<string> ExecutableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "GameLoop.exe", "GameLoopEmulator.exe", "GameLoopVm.exe", "GameLoopAssistant.exe",
        "GameLoopAssistantToast.exe", "GameLoopLauncher.exe", "GameLoopDldSvr.exe",
        "GameLoopXyAcc.exe", "CefRendererProcess.exe", "GLABoxHeadless.exe", "leishenSdk_yyb.exe"
    };

    private readonly string _statePath;

    public GameLoopAffinityService(string? statePath = null)
    {
        _statePath = statePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GameLoopPerformance", "process-affinity-state.json");
    }

    public bool HasPendingChanges => File.Exists(_statePath);

    public string Apply(int processorCount, IReadOnlyCollection<string> executables)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("GameLoop işlemci ataması yalnızca Windows'ta desteklenir.");
        }

        if (processorCount is < 1 or > 64 ||
            processorCount > IntPtr.Size * 8)
        {
            throw new ArgumentOutOfRangeException(
                nameof(processorCount), "İşlemci sayısı bu uygulamanın desteklediği aralıkta olmalı.");
        }

        if (GetActiveProcessorGroupCount() != 1)
        {
            throw new NotSupportedException(
                "Birden fazla Windows işlemci grubunda GameLoop işlemci ataması desteklenmiyor.");
        }

        var executablePaths = executables
            .Select(Path.GetFullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (executablePaths.Count == 0 || executablePaths.Any(static path => !IsApprovedPath(path)))
        {
            throw new UnauthorizedAccessException(
                "Yalnızca GameLoop kurulumundan doğrulanan işlemler değiştirilebilir.");
        }

        var state = ReadState();
        var matched = 0;
        var errors = new List<string>();
        foreach (var processName in executablePaths
                     .Select(Path.GetFileNameWithoutExtension)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var process in Process.GetProcessesByName(processName))
            {
                using (process)
                {
                    try
                    {
                        var processPath = process.MainModule?.FileName;
                        if (processPath is null ||
                            !executablePaths.Contains(Path.GetFullPath(processPath)))
                        {
                            continue;
                        }

                        var startTicks = process.StartTime.ToUniversalTime().Ticks;
                        var saved = state.FirstOrDefault(entry =>
                            entry.ProcessId == process.Id && entry.StartTicks == startTicks);
                        var normalizedPath = Path.GetFullPath(processPath);
                        if (saved is not null &&
                            !string.Equals(saved.ExecutablePath, normalizedPath, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidDataException(
                                $"PID {process.Id} için kayıtlı GameLoop yolu eşleşmiyor.");
                        }

                        var currentMask = ReadAffinityMask(process);
                        var originalMask = saved?.OriginalMask ?? currentMask;
                        var selectedMask = ProcessorAffinityMask.Select(processorCount, originalMask);
                        if (currentMask != selectedMask)
                        {
                            if (saved is null)
                            {
                                saved = new AffinitySnapshot(
                                    process.Id, startTicks, normalizedPath, originalMask);
                                state.Add(saved);
                                SaveState(state);
                            }

                            process.ProcessorAffinity = CreateAffinityMask(selectedMask);
                            if (ReadAffinityMask(process) != selectedMask)
                            {
                                throw new InvalidOperationException("İşlemci ataması doğrulanamadı.");
                            }
                        }

                        matched++;
                    }
                    catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or
                                                       NotSupportedException or UnauthorizedAccessException or
                                                       ArgumentException or InvalidDataException)
                    {
                        errors.Add($"{processName} (PID {process.Id}): {exception.Message}");
                    }
                }
            }
        }

        var status = matched == 0
            ? "GameLoop işlemleri henüz bulunamadı; işlemci ataması beklemede."
            : $"{matched} GameLoop işlemi {processorCount} mantıksal işlemciyle sınırlandı.";
        return errors.Count == 0
            ? status
            : $"{status} Bazı işlemler değiştirilemedi: {string.Join("; ", errors)}";
    }

    public void Restore()
    {
        if (!HasPendingChanges)
        {
            return;
        }

        var remaining = new List<AffinitySnapshot>();
        var errors = new List<Exception>();
        foreach (var entry in ReadState())
        {
            Process process;
            try
            {
                process = Process.GetProcessById(entry.ProcessId);
            }
            catch (ArgumentException)
            {
                continue;
            }

            using (process)
            {
                try
                {
                    if (process.HasExited ||
                        process.StartTime.ToUniversalTime().Ticks != entry.StartTicks)
                    {
                        continue;
                    }

                    if (!IsApprovedPath(entry.ExecutablePath))
                    {
                        throw new InvalidOperationException(
                            "Yedekteki işlem yolu GameLoop kurulumuyla eşleşmiyor.");
                    }

                    var path = process.MainModule?.FileName;
                    if (path is null ||
                        !string.Equals(
                            Path.GetFullPath(path), entry.ExecutablePath,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("İşlem yolu doğrulanamadı.");
                    }

                    var currentMask = ReadAffinityMask(process);
                    if (currentMask != entry.OriginalMask)
                    {
                        process.ProcessorAffinity = CreateAffinityMask(entry.OriginalMask);
                        if (ReadAffinityMask(process) != entry.OriginalMask)
                        {
                            throw new InvalidOperationException("Önceki işlemci ataması geri yüklenemedi.");
                        }
                    }
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                }
                catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or
                                                   NotSupportedException or UnauthorizedAccessException or
                                                   ArgumentException)
                {
                    remaining.Add(entry);
                    errors.Add(new InvalidOperationException(
                        $"PID {entry.ProcessId}: {exception.Message}", exception));
                }
            }
        }

        if (remaining.Count == 0)
        {
            File.Delete(_statePath);
        }
        else
        {
            SaveState(remaining);
        }

        if (errors.Count > 0)
        {
            throw new AggregateException("Bazı GameLoop işlemci atamaları geri yüklenemedi.", errors);
        }
    }

    private List<AffinitySnapshot> ReadState()
    {
        if (!HasPendingChanges)
        {
            return [];
        }

        using var stream = File.OpenRead(_statePath);
        var state = JsonSerializer.Deserialize<List<AffinitySnapshot>>(stream)
            ?? throw new InvalidDataException("GameLoop işlemci ataması yedeği okunamadı.");
        if (state.Any(static entry =>
                entry.ProcessId <= 0 || entry.StartTicks <= 0 || entry.OriginalMask == 0 ||
                string.IsNullOrWhiteSpace(entry.ExecutablePath) || !IsApprovedPath(entry.ExecutablePath)) ||
            state.GroupBy(static entry => (entry.ProcessId, entry.StartTicks)).Any(static group => group.Count() > 1))
        {
            throw new InvalidDataException("GameLoop işlemci ataması yedeğindeki kayıtlar geçersiz.");
        }

        return state;
    }

    private void SaveState(List<AffinitySnapshot> state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        var temporaryPath = $"{_statePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = File.Create(temporaryPath))
            {
                JsonSerializer.Serialize(stream, state);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, _statePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static bool IsApprovedPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !ExecutableNames.Contains(Path.GetFileName(path)))
        {
            return false;
        }

        var fullPath = Path.GetFullPath(path);
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        };
        return roots.Where(static root => !string.IsNullOrWhiteSpace(root))
            .SelectMany(static root => new[]
            {
                Path.Combine(root, "Tencent", "GameLoop", "Application"),
                Path.Combine(root, "Tencent", "GameLoopData", "Component", "GameLoop")
            })
            .Any(root => fullPath.StartsWith(
                Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase));
    }

    private static ulong ReadAffinityMask(Process process) =>
        IntPtr.Size == sizeof(int)
            ? unchecked((uint)process.ProcessorAffinity.ToInt32())
            : unchecked((ulong)process.ProcessorAffinity.ToInt64());

    private static IntPtr CreateAffinityMask(ulong mask) =>
        IntPtr.Size == sizeof(int)
            ? new IntPtr(unchecked((int)mask))
            : new IntPtr(unchecked((long)mask));

    [DllImport("kernel32.dll")]
    private static extern ushort GetActiveProcessorGroupCount();

    private sealed record AffinitySnapshot(
        int ProcessId, long StartTicks, string ExecutablePath, ulong OriginalMask);
}
