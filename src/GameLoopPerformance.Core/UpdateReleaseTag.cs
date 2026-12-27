namespace GameLoopPerformance.Core;

public static class UpdateReleaseTag
{
    private const string Prefix = "gameloop-performance-v";

    public static bool TryParse(string? tag, out Version? version)
    {
        version = null;
        if (tag is null || !tag.StartsWith(Prefix, StringComparison.Ordinal) ||
            !Version.TryParse(tag[Prefix.Length..], out var parsed) ||
            parsed.Build < 0 || parsed.Revision >= 0)
        {
            return false;
        }

        version = parsed;
        return true;
    }
}
