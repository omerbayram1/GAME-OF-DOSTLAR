using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace GameLoopPerformance;

public sealed class GraphicsProcessPriorityService
{
    private static readonly HashSet<string> ExecutableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "GameLoop.exe", "GameLoopEmulator.exe", "GameLoopVm.exe", "GameLoopAssistant.exe",
        "GameLoopAssistantToast.exe", "GameLoopLauncher.exe", "GameLoopDldSvr.exe",
        "GameLoopXyAcc.exe", "CefRendererProcess.exe", "GLABoxHeadless.exe", "leishenSdk_yyb.exe"
    };
    private readonly string _statePath;

    public GraphicsProcessPriorityService(string? statePath = null)
    {
        _statePath = statePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GameLoopPerformance", "process-priority-state.json");
    }

    public bool HasPendingChanges => File.Exists(_statePath);

    public string Apply(IReadOnlyCollection<string> executables)
    {
        var executablePaths = executables.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (executablePaths.Any(static path => !IsApprovedPath(path)))
        {
            throw new UnauthorizedAccessException("Yalnızca GameLoop kurulumundaki bilinen işlemler izlenebilir.");
        }

        var libraryPaths = executablePaths
            .Select(Path.GetDirectoryName)
            .Where(static directory => directory is not null)
            .SelectMany(static directory => new[]
            {
                Path.Combine(directory!, "opengl32.dll"),
                Path.Combine(directory!, "vulkan-1.dll")
            })
            .Where(File.Exists)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (libraryPaths.Count == 0)
        {
            return "GameLoop klasörlerinde OpenGL/Vulkan DLL dosyaları bulunamadı; öncelik uygulanmadı.";
        }

        var state = ReadState();
        var matched = 0;
        var errors = new List<string>();
        foreach (var name in executablePaths.Select(Path.GetFileNameWithoutExtension)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        var path = process.MainModule?.FileName;
                        if (path is null || !executablePaths.Contains(Path.GetFullPath(path)))
                        {
                            continue;
                        }

                        var loaded = process.Modules.Cast<ProcessModule>()
                            .Any(module => libraryPaths.Contains(Path.GetFullPath(module.FileName)));
                        if (!loaded)
                        {
                            continue;
                        }

                        var started = process.StartTime.ToUniversalTime().Ticks;
                        var saved = state.FirstOrDefault(entry => entry.ProcessId == process.Id && entry.StartTicks == started);
                        var priority = process.PriorityClass;
                        if (saved is null && priority != ProcessPriorityClass.High)
                        {
                            saved = new PrioritySnapshot(process.Id, started, path, priority);
                            state.Add(saved);
                            SaveState(state);
                        }

                        if (priority != ProcessPriorityClass.High)
                        {
                            process.PriorityClass = ProcessPriorityClass.High;
                        }

                        matched++;
                    }
                    catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or
                                                       NotSupportedException or UnauthorizedAccessException)
                    {
                        errors.Add($"{name} (PID {process.Id}): {exception.Message}");
                    }
                }
            }
        }

        var status = matched == 0
            ? "Eşleşen DLL kullanan işlem henüz doğrulanmadı."
            : $"{matched} eşleşen işlem yüksek öncelikte.";
        return errors.Count == 0
            ? status
            : $"{status} Bazı işlemler denetlenemedi veya değiştirilemedi: {string.Join("; ", errors)}";
    }

    public void Restore()
    {
        if (!HasPendingChanges)
        {
            return;
        }

        var remaining = new List<PrioritySnapshot>();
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
                    if (process.HasExited || process.StartTime.ToUniversalTime().Ticks != entry.StartTicks)
                    {
                        continue;
                    }

                    if (!IsApprovedPath(entry.ExecutablePath))
                    {
                        throw new InvalidOperationException("Yedekteki işlem yolu GameLoop kapsamında değil.");
                    }

                    var path = process.MainModule?.FileName;
                    if (path is null || !string.Equals(Path.GetFullPath(path), entry.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("İşlem yolu doğrulanamadı.");
                    }

                    if (process.PriorityClass != entry.OriginalPriority)
                    {
                        process.PriorityClass = entry.OriginalPriority;
                    }
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                    // The process no longer has a priority to restore.
                }
                catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or
                                                   NotSupportedException or UnauthorizedAccessException)
                {
                    remaining.Add(entry);
                    errors.Add(new InvalidOperationException($"PID {entry.ProcessId}: {exception.Message}", exception));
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
            throw new AggregateException("Bazı işlem öncelikleri geri yüklenemedi.", errors);
        }
    }

    private List<PrioritySnapshot> ReadState()
    {
        if (!HasPendingChanges)
        {
            return [];
        }

        using var stream = File.OpenRead(_statePath);
        return JsonSerializer.Deserialize<List<PrioritySnapshot>>(stream)
            ?? throw new InvalidDataException("İşlem önceliği yedeği okunamadı.");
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

    private void SaveState(List<PrioritySnapshot> state)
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

    private sealed record PrioritySnapshot(
        int ProcessId, long StartTicks, string ExecutablePath, ProcessPriorityClass OriginalPriority);
}
