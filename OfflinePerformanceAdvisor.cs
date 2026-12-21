using System;
using System.Collections.Generic;
using System.Linq;

namespace PUBG_Performance_Toolkit;

internal sealed record PerformanceSnapshot(int SampleCount, float? AverageCpuPercent, float? AverageRamPercent);

internal sealed class OfflinePerformanceAdvisor
{
    private const int SampleLimit = 30;
    private readonly Queue<(float Cpu, float? Ram)> _samples = new();
    public bool HasSamples => _samples.Count > 0;

    public void AddSample(float cpu, float availableRamMb, long totalRamMb)
    {
        float? validCpu = float.IsFinite(cpu) && cpu >= 0 && cpu <= 100
            ? cpu : null;
        if (validCpu is null)
        {
            Clear();
            return;
        }

        float? ram = totalRamMb > 0 && float.IsFinite(availableRamMb)
            && availableRamMb >= 0 && availableRamMb <= totalRamMb
                ? (totalRamMb - availableRamMb) / totalRamMb * 100
                : null;
        _samples.Enqueue((validCpu.Value, ram));
        if (_samples.Count > SampleLimit)
            _samples.Dequeue();
    }

    public void Clear() => _samples.Clear();

    public PerformanceSnapshot GetSnapshot()
    {
        if (_samples.Count == 0)
            return new PerformanceSnapshot(0, null, null);
        float? ram = _samples.Last().Ram.HasValue
            ? _samples.Where(sample => sample.Ram.HasValue).Average(sample => sample.Ram!.Value)
            : null;
        return new PerformanceSnapshot(_samples.Count, _samples.Average(sample => sample.Cpu), ram);
    }

    public string Describe(bool? gameLoopRunning)
    {
        if (_samples.Count == 0)
            return "CPU/RAM verisi bekleniyor veya sayaçlar okunamıyor.";

        float cpu = _samples.Average(sample => sample.Cpu);
        float[] ramSamples = _samples.Where(sample => sample.Ram.HasValue)
            .Select(sample => sample.Ram!.Value).ToArray();
        var lines = new List<string>
        {
            $"Yerel analiz • son {_samples.Count} örnek",
            $"CPU ortalaması: %{cpu:0}"
        };
        if (_samples.Count < 5)
            lines.Add("• Henüz az örnek var; ortalama değişebilir.");
        if (cpu >= 90)
            lines.Add("• CPU yükü çok yüksek; arka plandaki ağır uygulamaları kontrol edin.");
        else if (cpu >= 70)
            lines.Add("• CPU yükü yüksek; arka plandaki uygulamalar performansı etkileyebilir.");
        else
            lines.Add("• CPU yükü izleniyor; yüksek ortalama görülmedi.");

        if (!_samples.Last().Ram.HasValue)
            lines.Add("• Güncel RAM kullanım yüzdesi hesaplanamıyor.");
        else
        {
            float ram = ramSamples.Average();
            lines.Add($"RAM ortalaması: %{ram:0} ({ramSamples.Length} örnek)");
            if (ram >= 90)
                lines.Add("• RAM kullanımı çok yüksek; gereksiz uygulamaları kapatmayı deneyin.");
            else if (ram >= 75)
                lines.Add("• RAM kullanımı yüksek; boş belleği takip edin.");
            else
                lines.Add("• RAM kullanımı izleniyor; yüksek ortalama görülmedi.");
        }

        lines.Add(gameLoopRunning switch
        {
            true => "• GameLoop süreci algılandı; bu, PUBG'nin çalıştığını doğrulamaz.",
            false => "• GameLoop süreci bekleniyor.",
            null => "• GameLoop süreç durumu okunamadı."
        });
        lines.Add("• Windows Oyun Modu'nu ve resmi ekran kartı sürücüsünü kontrol edebilirsiniz.");
        lines.Add("FPS ve sıcaklık ölçülmüyor; GPU motoru durumu ayrı gösterilir.");
        return string.Join(Environment.NewLine, lines);
    }
}
