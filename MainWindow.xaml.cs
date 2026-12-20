using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Threading;
using System.Threading.Tasks;

namespace PUBG_Performance_Toolkit;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _updateTimer;
    private readonly DispatcherTimer _gameDetectionTimer;
    private readonly UserSettings _settings = new();
    private readonly UpdateService _updateService = new();
    private readonly GameLoopGameDetector _gameLoopGameDetector = new();
    private readonly GameLoopConfigDiscovery _configDiscovery = new();
    private readonly long _totalRamMb;
    private readonly string _gpuName;
    private ReleaseUpdate? _availableUpdate;
    private bool _gameDetectionInProgress;
    private bool _configDiscoveryInProgress;
    private PerformanceCounter? _cpuCounter;
    private PerformanceCounter? _availableRamCounter;

    public MainWindow()
    {
        InitializeComponent();
        try
        {
            var loadedSettings = UserSettings.Load();
            _settings.GameLoopExecutablePath =
                loadedSettings.GameLoopExecutablePath;
            _settings.SelectedProfile = loadedSettings.SelectedProfile;

            if (_settings.SelectedProfile is not null)
            {
                foreach (System.Windows.Controls.ComboBoxItem item
                         in ProfileComboBox.Items)
                {
                    if (item.Content?.ToString() == _settings.SelectedProfile)
                    {
                        ProfileComboBox.SelectedItem = item;
                        break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            FooterText.Text = $"Ayarlar yüklenemedi: {ex.Message}";
        }

        _totalRamMb = GetTotalPhysicalMemoryMb();
        _gpuName = GetGpuName();
        InitializeCounters();

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _timer.Tick += (_, _) => RefreshSystem();
        _timer.Start();

        _updateTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromHours(4)
        };
        _updateTimer.Tick += async (_, _) => await CheckForUpdatesAsync();
        _updateTimer.Start();

        _gameDetectionTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(15)
        };
        _gameDetectionTimer.Tick += async (_, _) =>
            await RefreshGameDetectionAsync();
        _gameDetectionTimer.Start();

        RefreshSystem();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await RefreshGameDetectionAsync();
        await FindGameLoopSettingsAsync();
        await CheckForUpdatesAsync();
    }

    private async void FindGameLoopSettings_Click(
        object sender, RoutedEventArgs e)
    {
        await FindGameLoopSettingsAsync();
    }

    private async Task FindGameLoopSettingsAsync()
    {
        if (_configDiscoveryInProgress || !IsLoaded)
            return;

        _configDiscoveryInProgress = true;
        FindGameLoopSettingsButton.IsEnabled = false;
        ConfigDiscoveryText.Text = "GameLoop ayar konumları taranıyor...";
        try
        {
            GameLoopConfigScanResult result =
                await Task.Run(_configDiscovery.Scan);
            var lines = new List<string>();
            lines.Add(result.InstallPaths.Count == 0
                ? "GameLoop kurulum yolu bulunamadı."
                : $"GameLoop kurulum yolu: {result.InstallPaths.Count}");

            foreach (string path in result.InstallPaths.Take(3))
                lines.Add(path);

            lines.Add(result.ConfigFiles.Count == 0
                ? "Config dosyası bulunamadı."
                : $"Aday config dosyası: {result.ConfigFiles.Count}");
            foreach (string path in result.ConfigFiles.Take(4))
                lines.Add(path);

            int settingCount = result.GraphicsRegistryEntries.Count
                + result.GraphicsConfigKeys.Count;
            lines.Add(settingCount == 0
                ? "Grafik/FPS adı taşıyan ayar anahtarı bulunamadı; dosyalara dokunulmadı."
                : $"Grafik/FPS ile ilişkili adlar bulundu: {settingCount}");
            foreach (string entry in result.GraphicsRegistryEntries.Take(4))
                lines.Add($"Kayıt: {entry}");
            foreach (string entry in result.GraphicsConfigKeys.Take(4))
                lines.Add($"Dosya: {entry}");

            ConfigDiscoveryText.Text = string.Join(
                Environment.NewLine, lines);
            FooterText.Text =
                "GameLoop ayar konumları taraması tamamlandı";
        }
        catch (Exception ex)
        {
            ConfigDiscoveryText.Text =
                $"GameLoop ayarları taranamadı: {ex.Message}";
            FooterText.Text = "Ayar konumu taraması başarısız";
        }
        finally
        {
            _configDiscoveryInProgress = false;
            FindGameLoopSettingsButton.IsEnabled = true;
        }
    }

    private async Task RefreshGameDetectionAsync()
    {
        if (_gameDetectionInProgress || !IsLoaded)
            return;

        _gameDetectionInProgress = true;
        try
        {
            GameLoopDetectionResult result =
                await _gameLoopGameDetector.DetectAsync();
            if (result.Game is not null)
            {
                PubgStatusText.Text =
                    $"{(result.GameLoopRunning ? "Bulundu" : "Çevrimdışı iz bulundu")} • {result.Game.Region}";
                PubgDetailText.Text =
                    $"{result.Game.PackageName} • {result.Game.DetectionSource}";
                return;
            }

            if (!result.GameLoopRunning)
            {
                PubgStatusText.Text = "Bulunamadı";
                PubgDetailText.Text =
                    "GameLoop kapalı ve PUBG Mobile için yerel kurulum kaydı bulunamadı.";
                return;
            }

            if (result.Game is null)
            {
                PubgStatusText.Text = "Henüz bulunamadı";
                PubgDetailText.Text = result.EmulatorDevice is null
                    ? "Emülatör çalışıyor; ADB cihazı görünmüyor veya oyun kurulu değil."
                    : $"Emülatör {result.EmulatorDevice} bağlı; desteklenen PUBG Mobile paketi kurulu değil.";
                return;
            }
        }
        catch (Exception ex)
        {
            PubgStatusText.Text = "Algılama başarısız";
            PubgDetailText.Text = ex.Message;
        }
        finally
        {
            _gameDetectionInProgress = false;
        }
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null)
        {
            await CheckForUpdatesAsync();
            return;
        }

        MessageBoxResult answer = MessageBox.Show(this,
            $"Sürüm {_availableUpdate.Version.ToString(3)} indirilecek ve uygulama yeniden başlatılacak. Devam edilsin mi?",
            "Güncelleme bulundu", MessageBoxButton.YesNo,
            MessageBoxImage.Information);
        if (answer != MessageBoxResult.Yes)
            return;

        UpdateButton.IsEnabled = false;
        try
        {
            FooterText.Text = "Güncelleme indiriliyor ve doğrulanıyor...";
            var package = await _updateService.DownloadAndVerifyAsync(
                _availableUpdate);
            UpdateService.StartUpdater(
                package.UpdaterPath,
                package.PackagePath,
                _availableUpdate.Sha256);
            Close();
        }
        catch (Exception ex)
        {
            FooterText.Text = $"Güncelleme başarısız: {ex.Message}";
            MessageBox.Show(this,
                $"Güncelleme kurulamadı: {ex.Message}",
                "Güncelleme hatası", MessageBoxButton.OK,
                MessageBoxImage.Error);
            UpdateButton.IsEnabled = true;
        }
    }

    private async Task CheckForUpdatesAsync()
    {
        if (!IsLoaded)
            return;

        UpdateButton.IsEnabled = false;
        UpdateButton.Content = "Denetleniyor...";
        try
        {
            _availableUpdate =
                await _updateService.CheckForUpdateAsync();
            if (_availableUpdate is null)
            {
                UpdateButton.Content = "Uygulama güncel";
                FooterText.Text =
                    $"Güncelleme denetlendi • {DateTime.Now:HH:mm:ss}";
            }
            else
            {
                UpdateButton.Content =
                    $"v{_availableUpdate.Version.ToString(3)} indir";
                FooterText.Text =
                    $"Yeni sürüm hazır: {_availableUpdate.Version.ToString(3)}";
            }
        }
        catch (Exception ex)
        {
            _availableUpdate = null;
            UpdateButton.Content = "Güncellemeleri denetle";
            FooterText.Text =
                $"Güncelleme kontrol edilemedi: {ex.Message}";
        }
        finally
        {
            UpdateButton.IsEnabled = true;
        }
    }

    private void InitializeCounters()
    {
        try
        {
            _cpuCounter = new PerformanceCounter(
                "Processor", "% Processor Time", "_Total");
            _availableRamCounter = new PerformanceCounter(
                "Memory", "Available MBytes");

            _ = _cpuCounter.NextValue();
            _ = _availableRamCounter.NextValue();
        }
        catch (Exception ex)
        {
            _cpuCounter?.Dispose();
            _availableRamCounter?.Dispose();
            _cpuCounter = null;
            _availableRamCounter = null;

            CpuText.Text = "CPU: kullanılamıyor";
            RamText.Text = "RAM: kullanılamıyor";
            FooterText.Text =
                $"Performans sayaçları kullanılamıyor: {ex.Message}";
        }
    }

    private bool TryReadCounters(out float cpu, out float availableRamMb)
    {
        cpu = 0;
        availableRamMb = 0;

        if (_cpuCounter is null || _availableRamCounter is null)
        {
            FooterText.Text =
                "Performans sayaçları kullanılamıyor";
            return false;
        }

        try
        {
            cpu = _cpuCounter.NextValue();
            availableRamMb = _availableRamCounter.NextValue();
            return true;
        }
        catch (Exception ex)
        {
            CpuText.Text = "CPU: okunamadı";
            RamText.Text = "RAM: okunamadı";
            FooterText.Text =
                $"Sayaç okuma hatası: {ex.Message}";
            return false;
        }
    }

    private void RefreshSystem()
    {
        try
        {
            if (!TryReadCounters(out float cpu, out float availableRamMb))
                return;

            long totalRamMb = _totalRamMb;
            float usedRamMb = Math.Max(0, totalRamMb - availableRamMb);
            float ramPercent = totalRamMb > 0 ? usedRamMb / totalRamMb * 100 : 0;

            CpuText.Text = $"CPU: {cpu:0}%";
            RamText.Text = $"RAM: {ramPercent:0}%";
            RamDetailText.Text =
                $"{availableRamMb:0} MB boş / {totalRamMb:0} MB toplam";

            var gameLoopProcessNames = new[]
            {
                "AndroidEmulatorEn", "aow_exe", "AndroidProcess",
                "AppMarket", "GameLoop"
            };
            var processes = Process.GetProcesses();
            try
            {
                var game = processes.Where(p => gameLoopProcessNames.Contains(
                        p.ProcessName, StringComparer.OrdinalIgnoreCase))
                    .OrderByDescending(p =>
                {
                    try { return p.WorkingSet64; }
                    catch { return 0; }
                }).FirstOrDefault();

                if (game is not null)
                {
                    GameStatusText.Text = "GameLoop çalışıyor";
                    GameDetailText.Text =
                        $"{game.ProcessName} • Bellek: {game.WorkingSet64 / 1024.0 / 1024.0:0} MB";
                    FooterText.Text =
                        $"İzleme aktif • {DateTime.Now:HH:mm:ss}";
                }
                else
                {
                    GameStatusText.Text = "GameLoop bulunamadı";
                    GameDetailText.Text = "Emülatör işlemi bekleniyor";
                }
            }
            finally
            {
                foreach (Process process in processes)
                    process.Dispose();
            }

            GpuText.Text = $"GPU: {_gpuName}";
        }
        catch (Exception ex)
        {
            FooterText.Text = $"İzleme hatası: {ex.Message}";
        }
    }

    private static long GetTotalPhysicalMemoryMb()
    {
        try
        {
            using var searcher =
                new ManagementObjectSearcher(
                    "SELECT TotalPhysicalMemory FROM Win32_ComputerSystem");

            foreach (ManagementObject item in searcher.Get())
            {
                if (ulong.TryParse(item["TotalPhysicalMemory"]?.ToString(),
                        out ulong bytes))
                    return (long)(bytes / 1024 / 1024);
            }
        }
        catch
        {
        }

        return 0;
    }

    private static string GetGpuName()
    {
        try
        {
            using var searcher =
                new ManagementObjectSearcher(
                    "SELECT Name FROM Win32_VideoController");

            foreach (ManagementObject item in searcher.Get())
            {
                string? name = item["Name"]?.ToString();
                if (!string.IsNullOrWhiteSpace(name))
                    return name;
            }
        }
        catch
        {
        }

        return "Algılanamadı";
    }

    private void AnalyzeButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadCounters(out float cpu, out float availableRamMb))
        {
            RecommendationsText.Text =
                "Performans sayaçları şu anda okunamadı. Uygulamayı tekrar açmayı deneyin.";
            return;
        }

        long totalRamMb = GetTotalPhysicalMemoryMb();
        float ramPercent = totalRamMb > 0
            ? (totalRamMb - availableRamMb) / totalRamMb * 100
            : 0;

        var items = new System.Collections.Generic.List<string>();

        if (cpu >= 90)
            items.Add("• CPU yükü çok yüksek; arka plandaki uygulamaları kapatın.");
        else if (cpu >= 70)
            items.Add("• CPU orta-yüksek seviyede; ağır uygulamalar FPS düşürebilir.");
        else
            items.Add("• CPU yükü şu an uygun görünüyor.");

        if (ramPercent >= 90)
            items.Add("• RAM doluluk oranı kritik; tarayıcı sekmelerini azaltın.");
        else if (ramPercent >= 75)
            items.Add("• RAM doluluk oranı yüksek; gereksiz uygulamaları kapatın.");
        else
            items.Add("• RAM kullanımı dengeli görünüyor.");

        items.Add("• PUBG’da Öncelik 'Yüksek' olarak ayarlamak yerine Windows Oyun Modu'nu açık tutun.");
        items.Add("• Sürücüleri resmi GPU uygulamasından güncelleyin.");
        items.Add("• Windows'ta eski arka plan uygulamalarını otomatik başlatmadan kapatın.");

        RecommendationsText.Text = string.Join(Environment.NewLine, items);
        FooterText.Text =
            $"Analiz tamamlandı • {DateTime.Now:HH:mm:ss}";
    }

    private void ShowProfile_Click(object sender, RoutedEventArgs e)
    {
        long totalRamMb = _totalRamMb;
        string gpu = _gpuName;
        string selectedProfile =
            (ProfileComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)
            ?.Content?.ToString() ?? "Donanıma göre otomatik";
        _settings.SelectedProfile =
            (ProfileComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)
            ?.Content?.ToString();
        try
        {
            _settings.Save();
        }
        catch (Exception ex)
        {
            FooterText.Text = $"Profil tercihi kaydedilemedi: {ex.Message}";
        }

        if (selectedProfile == "Donanıma göre otomatik")
        {
            bool integratedGpu = gpu.Contains("Intel UHD",
                    StringComparison.OrdinalIgnoreCase)
                || gpu.Contains("Intel HD", StringComparison.OrdinalIgnoreCase);
            selectedProfile = totalRamMb < 8192 || integratedGpu
                ? "Akıcı / FPS öncelikli"
                : "Dengeli";
        }

        int emulatorRamMb = totalRamMb < 8192 ? 2048
            : totalRamMb < 16384 ? 4096 : 6144;
        int logicalProcessors = Math.Max(1, Environment.ProcessorCount);
        int emulatorCores = Math.Clamp(logicalProcessors / 2, 2, 8);

        string resolution = selectedProfile switch
        {
            "Akıcı / FPS öncelikli" => "1280×720",
            "Görsel kalite öncelikli" => "1920×1080 (sistem kaldırıyorsa)",
            _ => "1600×900"
        };
        string graphics = selectedProfile == "Görsel kalite öncelikli"
            ? "Balanced; kare hızı için cihazın sunduğu en yüksek kararlı seçenek"
            : "Smooth + seçenek varsa Extreme (60 FPS)";

        GameLoopSettingsText.Text =
            $"Seçilen profil: {selectedProfile} (GPU: {gpu})\n" +
            $"GameLoop motoru: Smart Mode; grafik sorunu varsa DirectX+ ve OpenGL+ seçeneklerini ayrı ayrı deneyin.\n" +
            $"Kaynak: {emulatorCores} CPU çekirdeği, {emulatorRamMb} MB bellekle başlayın (toplam {totalRamMb:0} MB RAM algılandı).\n" +
            $"Ekran: {resolution}, DPI 160.\n" +
            $"PUBG Mobile: {graphics}; gölgeler kapalı, otomatik grafik ayarı kapalı.\n" +
            "90/120 FPS yalnızca oyun menüsünde sunuluyor ve ekranınız destekliyorsa seçin; ısınma/takılma olursa 60 FPS'e dönün.";
    }

    private void LaunchGameLoop_Click(object sender, RoutedEventArgs e)
    {
        string? executablePath = _settings.GameLoopExecutablePath;
        if (string.IsNullOrWhiteSpace(executablePath)
            || !File.Exists(executablePath)
            || !IsSupportedGameLoopLauncher(executablePath))
        {
            var dialog = new OpenFileDialog
            {
                Title = "GameLoop başlatıcısını seçin",
                Filter = "GameLoop başlatıcısı (AppMarket.exe)|AppMarket.exe",
                FileName = "AppMarket.exe",
                CheckFileExists = true
            };

            if (dialog.ShowDialog(this) != true)
                return;

            executablePath = dialog.FileName;
            if (!IsSupportedGameLoopLauncher(executablePath))
            {
                MessageBox.Show(this,
                    "GameLoop'un AppMarket.exe dosyasını seçin.",
                    "Geçersiz dosya", MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            _settings.GameLoopExecutablePath = executablePath;
            try
            {
                _settings.Save();
            }
            catch (Exception ex)
            {
                FooterText.Text =
                    $"Başlatıcı yolu kaydedilemedi: {ex.Message}";
            }
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = executablePath,
                UseShellExecute = true
            });
            FooterText.Text = "GameLoop başlatılıyor...";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                $"GameLoop başlatılamadı: {ex.Message}",
                "Başlatma hatası", MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private static bool IsSupportedGameLoopLauncher(string path) =>
        string.Equals(Path.GetFileName(path), "AppMarket.exe",
            StringComparison.OrdinalIgnoreCase);

    private async void HealthCheckButton_Click(object sender, RoutedEventArgs e)
    {
        AnalyzeButton.IsEnabled = false;
        try
        {
            RecommendationsText.Text = "Bilgisayar kontrol ediliyor...";
            string report = await Task.Run(GetHardwareHealthReport);
            RecommendationsText.Text = report;
            FooterText.Text = $"Sistem kontrolü tamamlandı • {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception ex)
        {
            RecommendationsText.Text =
                $"Sistem kontrolü yapılamadı: {ex.Message}";
            FooterText.Text = "Sistem kontrolü başarısız";
        }
        finally
        {
            AnalyzeButton.IsEnabled = true;
        }
    }

    private static string GetHardwareHealthReport()
    {
        var report = new List<string>
        {
            $"Windows: {Environment.OSVersion}",
            $"64-bit işletim sistemi: {(Environment.Is64BitOperatingSystem ? "Evet" : "Hayır")}",
            $"Toplam RAM: {GetTotalPhysicalMemoryMb():N0} MB"
        };

        using (var searcher = new ManagementObjectSearcher(
                   "SELECT Name, NumberOfCores, NumberOfLogicalProcessors, VirtualizationFirmwareEnabled FROM Win32_Processor"))
        {
            foreach (ManagementObject processor in searcher.Get())
            {
                using (processor)
                {
                    report.Add(
                        $"CPU: {processor["Name"]} • {processor["NumberOfCores"]} çekirdek / {processor["NumberOfLogicalProcessors"]} mantıksal işlemci");
                    string virtualization =
                        processor["VirtualizationFirmwareEnabled"]?.ToString()
                        ?? "Bilinmiyor";
                    report.Add($"BIOS sanallaştırması: {virtualization}");
                    if (string.Equals(virtualization, "False",
                            StringComparison.OrdinalIgnoreCase))
                        report.Add("Öneri: GameLoop için sanallaştırmayı BIOS/UEFI'den etkinleştirin.");
                }
            }
        }

        using (var searcher = new ManagementObjectSearcher(
                   "SELECT Name, DriverVersion FROM Win32_VideoController"))
        {
            foreach (ManagementObject adapter in searcher.Get())
            {
                using (adapter)
                    report.Add(
                        $"GPU/sürücü: {adapter["Name"]} • {adapter["DriverVersion"]}");
            }
        }

        report.Add("Not: GPU sıcaklığı ve gerçek oyun FPS'i bu kontrolde ölçülmüyor.");
        return string.Join(Environment.NewLine, report);
    }

    private async void BenchmarkButton_Click(object sender, RoutedEventArgs e)
    {
        BenchmarkButton.IsEnabled = false;
        var readings = new List<(float Cpu, float Ram)>();
        long totalRamMb = GetTotalPhysicalMemoryMb();

        try
        {
            for (int second = 1; second <= 30; second++)
            {
                if (!TryReadCounters(out float cpu, out float availableRamMb))
                    return;

                float ramPercent = totalRamMb > 0
                    ? Math.Clamp((totalRamMb - availableRamMb) /
                        totalRamMb * 100, 0, 100)
                    : 0;
                readings.Add((cpu, ramPercent));
                FooterText.Text = $"Performans testi • {second}/30 sn";
                await Task.Delay(TimeSpan.FromSeconds(1));
            }

            float averageCpu = readings.Average(x => x.Cpu);
            float maximumCpu = readings.Max(x => x.Cpu);
            float averageRam = readings.Average(x => x.Ram);
            float maximumRam = readings.Max(x => x.Ram);

            RecommendationsText.Text =
                $"30 saniyelik sistem testi tamamlandı.\n" +
                $"CPU ortalama / tepe: {averageCpu:0}% / {maximumCpu:0}%\n" +
                $"RAM ortalama / tepe: {averageRam:0}% / {maximumRam:0}%\n\n" +
                "Not: Bu test gerçek oyun FPS'ini ölçmez; FPS ölçümü için GameLoop'un sunduğu oyun içi FPS göstergesini kullanın.";
            FooterText.Text = $"Test tamamlandı • {DateTime.Now:HH:mm:ss}";
        }
        finally
        {
            BenchmarkButton.IsEnabled = true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _updateTimer.Stop();
        _gameDetectionTimer.Stop();
        _cpuCounter?.Dispose();
        _availableRamCounter?.Dispose();
        base.OnClosed(e);
    }
}