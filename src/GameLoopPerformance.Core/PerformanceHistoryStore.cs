using System.Text.Json;

namespace GameLoopPerformance.Core;

public sealed record PerformanceHistoryPoint(
    DateTimeOffset RecordedAt,
    double? CpuPercent,
    ulong MemoryUsedBytes,
    ulong MemoryTotalBytes);

public sealed class PerformanceHistoryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _statePath;
    private readonly int _maximumPoints;

    public PerformanceHistoryStore(string statePath, int maximumPoints = 360)
    {
        if (maximumPoints < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumPoints));
        }

        _statePath = statePath;
        _maximumPoints = maximumPoints;
    }

    public static PerformanceHistoryStore CreateDefault()
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GameLoopPerformance");
        return new PerformanceHistoryStore(Path.Combine(directory, "performance-history.json"));
    }

    public IReadOnlyList<PerformanceHistoryPoint> Load()
    {
        if (!File.Exists(_statePath))
        {
            return [];
        }

        return JsonSerializer.Deserialize<List<PerformanceHistoryPoint>>(File.ReadAllText(_statePath), JsonOptions)
            ?.TakeLast(_maximumPoints).ToList() ?? [];
    }

    public void Append(PerformanceHistoryPoint point)
    {
        var points = Load().Append(point).TakeLast(_maximumPoints).ToList();
        var directory = Path.GetDirectoryName(_statePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = $"{_statePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(points, JsonOptions));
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
