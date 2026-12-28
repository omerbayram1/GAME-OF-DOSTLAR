using System.Globalization;
using System.IO;
using System.Diagnostics;
using GLCore = GLPerfomanceSuite.Core;
using GLContracts = GLPerfomanceSuite.Contracts;

namespace GameLoopPerformance;

public sealed record GlsuiteDisplayState(
    string Resolution,
    int FrameRate,
    string Version);

public sealed record GlsuitePubgGraphicsState(
    int LobbyFps,
    int MatchFps,
    int LobbyQuality,
    int MatchQuality,
    bool AutoAdapt);

public sealed class GlsuiteIntegrationService
{
    public string? DatabaseDirectory { get; private set; }

    public GlsuiteDisplayState ReadDisplay()
    {
        var store = GLCore.GameLoopPubgStore.OpenForCurrentUser();
        var display = store.Read()
            ?? throw new InvalidOperationException("Kayıtlı GameLoop görüntü ayarı bulunamadı.");
        var version = store.ReadInstalledPubgVersion() ?? "Bilinmiyor";
        return new GlsuiteDisplayState(display.ResolutionLabel, display.FrameRate, version);
    }

    public GlsuitePubgGraphicsState ReadPubgGraphics()
    {
        var installation = GLCore.GameLoopDiscovery.Detect()
            ?? throw new InvalidOperationException("GameLoop kurulumu bulunamadı.");
        var store = new GLCore.PubgGraphicsStore(installation);
        var graphics = store.Read()
            ?? throw new InvalidOperationException("PUBG grafik ayarı okunamadı.");
        return new GlsuitePubgGraphicsState(
            graphics.LobbyFps,
            graphics.MatchFps,
            graphics.LobbyQuality,
            graphics.MatchQuality,
            graphics.AutoAdapt);
    }

    public void ApplyPubgGraphics(
        GLCore.PubgFramePreset matchFps,
        GLCore.PubgFramePreset lobbyFps,
        GLCore.PubgVideoQuality matchQuality,
        GLCore.PubgVideoQuality lobbyQuality)
    {
        EnsureNoSeparateGlsuiteRunning();
        var installation = GLCore.GameLoopDiscovery.Detect()
            ?? throw new InvalidOperationException("GameLoop kurulumu bulunamadı.");
        var store = new GLCore.PubgGraphicsStore(installation);
        var settings = new GLCore.PubgGraphicsSettings(
            lobbyFps,
            matchFps,
            lobbyQuality,
            matchQuality);
        store.Apply(settings, CreateBackupDirectory());
        var readback = store.Read();
        if (readback is null)
            throw new InvalidOperationException("PUBG ayarları yazıldı fakat okunamadı.");
    }

    public GLCore.GameLoopFrameGenState ReadFrameGeneration()
    {
        return GLCore.GameLoopPubgStore.OpenForCurrentUser().ReadFrameGeneration();
    }

    public void ApplyFrameGeneration(
        bool enabled,
        GLCore.GameLoopFrameGenMode mode,
        bool lowLatency,
        int precision,
        bool pauseForRecording,
        bool matchDisplayRefresh)
    {
        EnsureNoSeparateGlsuiteRunning();
        var store = GLCore.GameLoopPubgStore.OpenForCurrentUser();
        var settings = new GLCore.GameLoopFrameGeneration(
            mode,
            lowLatency,
            Math.Clamp(precision, 1, 100),
            pauseForRecording,
            matchDisplayRefresh);
        var before = store.ReadFrameGeneration();
        if (!enabled)
        {
            settings = new GLCore.GameLoopFrameGeneration(
                GLCore.GameLoopFrameGenMode.Off,
                lowLatency,
                Math.Clamp(precision, 1, 100),
                pauseForRecording,
                matchDisplayRefresh);
        }
        var version = store.ReadInstalledPubgVersion() ?? "Bilinmiyor";
        store.ApplyFrameGeneration(settings, CreateBackupDirectory(), version);
        var current = store.ReadFrameGeneration();
        if (current.On != enabled)
        {
            throw new InvalidOperationException(
                $"Frame Generation durumu doğrulanamadı. Önceki: {before}, Yeni: {current}");
        }
    }

    public string ReadRendererMode()
    {
        var installation = GLCore.GameLoopDiscovery.Detect()
            ?? throw new InvalidOperationException("GameLoop kurulumu bulunamadı.");
        if (!GLCore.GameLoopRendererSettings.Supports(installation))
        {
            return "Desteklenmiyor";
        }
        var openGl = GLCore.GameLoopRendererSettings.Read(installation);
        var vulkan = GLCore.GameLoopRendererSettings.ReadVulkanForced();
        return GLCore.GameLoopRendererSync.ModeFor(openGl, vulkan);
    }

    public void ApplyRendererMode(string mode)
    {
        EnsureNoSeparateGlsuiteRunning();
        var installation = GLCore.GameLoopDiscovery.Detect()
            ?? throw new InvalidOperationException("GameLoop kurulumu bulunamadı.");
        var openGl = mode == "OpenGL";
        var vulkan = mode == "Vulkan";
        GLCore.GameLoopRendererSync.Apply(installation, openGl, vulkan);
    }

    public GlsuiteDisplayState ApplyDisplay(int width, int height, int fps)
    {
        EnsureNoSeparateGlsuiteRunning();
        var store = GLCore.GameLoopPubgStore.OpenForCurrentUser();
        var size = new GLCore.GameLoopPixelSize(width, height);
        var requested = GLCore.GameLoopPubgStore.ExactDisplay(size, fps);
        if (requested is null)
            throw new InvalidOperationException("GLSuite bu çözünürlük/FPS kombinasyonunu oluşturamadı.");
        var before = store.Read();
        var version = store.ReadInstalledPubgVersion() ?? "Bilinmiyor";
        var expected = before ?? requested;
        store.Apply(
            requested,
            CreateBackupDirectory(),
            version,
            expected,
            size,
            null,
            null);
        var current = store.Read();
        if (current is null || current.FrameRate != fps ||
            current.TargetResolution is not { Width: var currentWidth, Height: var currentHeight } ||
            currentWidth != width ||
            currentHeight != height)
        {
            throw new InvalidOperationException("GLSuite görüntü ayarı yazıldı fakat doğrulanamadı.");
        }
        return new GlsuiteDisplayState(current.ResolutionLabel, current.FrameRate, version);
    }

    public (double? Cpu, double? Gpu, string? Reason) ReadTemperatures()
    {
        var temperatures = GLCore.HardwareTemperatures.Read(
            readCpu: true,
            readGpu: true,
            readGpuPower: false);
        return (
            temperatures.Cpu,
            temperatures.Gpu,
            temperatures.CpuUnavailableReason);
    }

    public bool InstallCpuSensorDriver()
    {
        var appDirectory = AppContext.BaseDirectory;
        if (!GLCore.CpuSensorDriver.IsInstalled)
        {
            var exitCode = GLCore.CpuSensorDriver.InstallAsync(appDirectory).GetAwaiter().GetResult();
            if (exitCode != 0)
            {
                throw new InvalidOperationException(
                    $"PawnIO sürücüsü kurulamadı. Kurulum sonucu: {exitCode}");
            }
        }
        return GLCore.CpuSensorDriver.IsInstalled;
    }

    private string CreateBackupDirectory()
    {
        DatabaseDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GameLoopPerformance",
            "GLSuite-Backups",
            DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(DatabaseDirectory);
        return DatabaseDirectory;
    }

    private static void EnsureNoSeparateGlsuiteRunning()
    {
        var processes = Process.GetProcessesByName("GLPerfomanceSuite");
        try
        {
            if (processes.Length > 0)
            {
                throw new InvalidOperationException(
                    "Ayrı GL Performance Suite açık. Çakışmayı önlemek için kapatıp birleşik uygulamadan tekrar deneyin.");
            }
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }
}
