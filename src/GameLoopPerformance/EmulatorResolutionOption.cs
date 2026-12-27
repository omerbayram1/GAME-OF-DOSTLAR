namespace GameLoopPerformance;

public sealed record EmulatorResolutionOption(string Name, int Width, int Height, int Dpi)
{
    public static IReadOnlyList<EmulatorResolutionOption> Available { get; } =
    [
        new("720p · 1280 x 720", 1280, 720, 240),
        new("1080p · 1920 x 1080", 1920, 1080, 320),
        new("2K · 2560 x 1440", 2560, 1440, 480),
        new("4K · 3840 x 2160 (GameLoop desteğine bağlı)", 3840, 2160, 640),
        new("4:3 · 1440 x 1080", 1440, 1080, 400),
        new("4:3 · 1920 x 1440", 1920, 1440, 320),
        new("Özel çözünürlük (değerleri aşağıda düzenle)", 0, 0, 0)
    ];
}
