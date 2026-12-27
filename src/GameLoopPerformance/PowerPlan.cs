namespace GameLoopPerformance;

public sealed record PowerPlan(Guid Id, string Name)
{
    public override string ToString() => Name;
}
