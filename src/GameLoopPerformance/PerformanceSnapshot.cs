namespace GameLoopPerformance;

public sealed record PerformanceSnapshot(double? CpuPercent, double MemoryUsedBytes, double MemoryTotalBytes)
{
    public double MemoryPercent => MemoryTotalBytes <= 0 ? 0 : MemoryUsedBytes / MemoryTotalBytes * 100;
}
