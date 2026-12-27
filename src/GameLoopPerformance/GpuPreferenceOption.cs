namespace GameLoopPerformance;

public sealed record GpuPreferenceOption(int Value, string Name)
{
    public override string ToString() => Name;

    public static IReadOnlyList<GpuPreferenceOption> Available { get; } =
    [
        new(2, "Yüksek performans"),
        new(0, "Windows varsayılanı"),
        new(1, "Güç tasarrufu")
    ];
}
