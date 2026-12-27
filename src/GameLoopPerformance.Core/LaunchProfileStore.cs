using System.Text.Json;

namespace GameLoopPerformance.Core;

public sealed record LaunchProfile(
    string Name,
    Guid PowerPlanId,
    int GpuPreference,
    int ResolutionWidth,
    int ResolutionHeight,
    int ResolutionDpi,
    bool NvidiaEnabled,
    int NvidiaTextureQuality,
    int NvidiaVSync,
    bool HighPriority,
    string? LaunchPath,
    string? ShortcutPath,
    int? GameLoopProcessorCount = null);

public sealed class LaunchProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _statePath;

    public LaunchProfileStore(string statePath)
    {
        _statePath = statePath;
    }

    public static LaunchProfileStore CreateDefault()
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GameLoopPerformance");
        return new LaunchProfileStore(Path.Combine(directory, "launch-profiles.json"));
    }

    public IReadOnlyList<LaunchProfile> Load()
    {
        if (!File.Exists(_statePath))
        {
            return [];
        }

        var profiles = JsonSerializer.Deserialize<List<LaunchProfile>>(File.ReadAllText(_statePath), JsonOptions);
        return profiles?.Where(static profile =>
                !string.IsNullOrWhiteSpace(profile.Name) &&
                profile.ResolutionWidth is >= 640 and <= 7680 &&
                profile.ResolutionHeight is >= 480 and <= 4320 &&
                profile.ResolutionDpi is >= 100 and <= 1000 &&
                (profile.GameLoopProcessorCount is null or >= 1 and <= 64))
            .ToList() ?? [];
    }

    public void Save(IReadOnlyCollection<LaunchProfile> profiles)
    {
        var directory = Path.GetDirectoryName(_statePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = $"{_statePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(profiles, JsonOptions));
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
}
