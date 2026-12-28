using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using GameLoopPerformance.Core;

namespace GameLoopPerformance;

public partial class MainWindow : Window
{
    private readonly BackupService _backupService = BackupService.CreateDefault();
    private readonly GameLoopInventoryScanner _inventoryScanner = new();
    private readonly OptimizationService _optimizationService = new();
    private readonly TempCleanupService _tempCleanupService = TempCleanupService.CreateDefault();
    private readonly WindowsPerformanceMonitor _performanceMonitor = new();
    private readonly UpdateService _updateService = new();
    private readonly GraphicsProcessPriorityService _priorityService = new();
    private readonly GameLoopAffinityService _affinityService = new();
    private readonly GameFileScanService _gameFileScanService = new();
    private readonly LaunchProfileStore _launchProfileStore = LaunchProfileStore.CreateDefault();
    private readonly PerformanceHistoryStore _performanceHistoryStore = PerformanceHistoryStore.CreateDefault();
    private readonly ScreenRecordingService _screenRecordingService = new();
    private readonly GlsuiteIntegrationService _glsuiteService = new();
    private readonly DispatcherTimer _metricsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _priorityTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly string _gameShortcutStatePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GameLoopPerformance", "game-shortcut.txt");
    private readonly string _gameFileScanReportPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GameLoopPerformance", "game-file-scan-report.json");
    private readonly string _appearanceStatePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GameLoopPerformance", "appearance.txt");
    private static readonly JsonSerializerOptions GameFileScanJsonOptions = new() { WriteIndented = true };
    private Task<string>? _priorityTask;
    private IReadOnlyCollection<string> _priorityExecutables = [];
    private int? _monitoredProcessorCount;
    private bool _monitoredHighPriority;
    private bool _priorityMonitoring;
    private string? _gameShortcutPath;
    private bool _allowClose;
    private bool _closeRestoreInProgress;
    private bool _recoveryBlocked;
    private bool _isBusy;
    private int _statusTicks;
    private CancellationTokenSource? _gameFileScanCancellation;
    private GameFileScanReport? _gameFileScanReport;
    private string _recordingFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        "GameLoopPerformance");

    public MainWindow()
    {
        InitializeComponent();
        var appVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        AppVersionText.Text = $"v{appVersion?.Major ?? 0}.{appVersion?.Minor ?? 0}.{appVersion?.Build ?? 0}";
        GpuPreferenceComboBox.ItemsSource = GpuPreferenceOption.Available;
        EmulatorResolutionComboBox.ItemsSource = EmulatorResolutionOption.Available;
        EmulatorResolutionComboBox.SelectedItem =
            EmulatorResolutionOption.Available.First(static option => option.Width == 1920 && option.Height == 1440);
        NvidiaTextureQualityComboBox.ItemsSource = NvidiaProfileService.TextureQualityOptions;
        NvidiaTextureQualityComboBox.SelectedItem = NvidiaProfileService.TextureQualityOptions[0];
        NvidiaVSyncComboBox.ItemsSource = NvidiaProfileService.VSyncOptions;
        NvidiaVSyncComboBox.SelectedItem = NvidiaProfileService.VSyncOptions[0];
        ProcessorCountComboBox.ItemsSource = Enumerable.Range(1, 64)
            .Select(static count => new ProcessorCountOption(
                $"{count} mantıksal işlemci", count))
            .Prepend(new ProcessorCountOption("Windows varsayılanı", null))
            .ToArray();
        ProcessorCountComboBox.SelectedIndex = 0;
        GpuPreferenceComboBox.SelectedItem =
            GpuPreferenceOption.Available.First(static option => option.Value == 2);
        MatchFpsComboBox.ItemsSource = Enum.GetValues<GLPerfomanceSuite.Core.PubgFramePreset>();
        LobbyFpsComboBox.ItemsSource = Enum.GetValues<GLPerfomanceSuite.Core.PubgFramePreset>();
        MatchQualityComboBox.ItemsSource = Enum.GetValues<GLPerfomanceSuite.Core.PubgVideoQuality>();
        LobbyQualityComboBox.ItemsSource = Enum.GetValues<GLPerfomanceSuite.Core.PubgVideoQuality>();
        MatchFpsComboBox.SelectedItem = GLPerfomanceSuite.Core.PubgFramePreset.Extreme;
        LobbyFpsComboBox.SelectedItem = GLPerfomanceSuite.Core.PubgFramePreset.Ultra;
        MatchQualityComboBox.SelectedItem = GLPerfomanceSuite.Core.PubgVideoQuality.Hdr;
        LobbyQualityComboBox.SelectedItem = GLPerfomanceSuite.Core.PubgVideoQuality.Smooth;
        DisplayFpsComboBox.ItemsSource = new[] { 30, 40, 60, 90, 120, 144, 240 };
        DisplayFpsComboBox.SelectedItem = 60;
        FrameGenerationModeComboBox.ItemsSource =
            Enum.GetValues<GLPerfomanceSuite.Core.GameLoopFrameGenMode>();
        FrameGenerationModeComboBox.SelectedItem =
            GLPerfomanceSuite.Core.GameLoopFrameGenMode.Adaptive;
        RecordingQualityComboBox.ItemsSource = ScreenRecordingService.Qualities;
        RecordingQualityComboBox.SelectedItem = ScreenRecordingService.Qualities[1];
        RefreshRecordingTargets();
        RecordingFolderTextBox.Text = _recordingFolder;
        SystemAudioLevelSlider.ValueChanged += (_, _) =>
            SystemAudioLevelText.Text = $"{SystemAudioLevelSlider.Value:0}%";
        MicrophoneLevelSlider.ValueChanged += (_, _) =>
            MicrophoneLevelText.Text = $"{MicrophoneLevelSlider.Value:0}%";
        LoadGameShortcut();
        LoadEmulatorResolution();
        LoadLaunchProfiles();
        LoadAppearance();
        RefreshPerformanceHistory();
        RefreshBackups();
        RestoreSettingsButton.IsEnabled = HasPendingSettings;
        _metricsTimer.Tick += (_, _) => UpdatePerformanceMetrics();
        _priorityTimer.Tick += async (_, _) => await ScanProcessPriorityAsync();
        Loaded += async (_, _) => await InitializeAsync();
        Closed += (_, _) =>
        {
            _metricsTimer.Stop();
            _gameFileScanCancellation?.Cancel();
            _screenRecordingService.Dispose();
        };
        Closing += Window_Closing;
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e)
    {
        NavigateTo(2);
        await ScanAsync();
    }

    private void NavigateButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && int.TryParse(tag, out var index))
        {
            NavigateTo(index);
        }
    }

    private void NavigateTo(int index)
    {
        Pages.SelectedIndex = index;
        switch (index)
        {
            case 0:
                HomeNav.IsChecked = true;
                break;
            case 1:
                PerformanceNav.IsChecked = true;
                break;
            case 2:
                InventoryNav.IsChecked = true;
                break;
            case 3:
                BackupNav.IsChecked = true;
                break;
            case 4:
                ControlsNav.IsChecked = true;
                break;
            case 5:
                RecordingNav.IsChecked = true;
                break;
            case 6:
                FileScanNav.IsChecked = true;
                break;
        }
    }

    private async void BackupButton_Click(object sender, RoutedEventArgs e)
    {
        if (EnsureGameLoopStopped() is false)
        {
            return;
        }

        try
        {
            var files = _backupService.FindEligibleFiles();
            if (files.Count == 0)
            {
                MessageBox.Show(
                    "Yedeklenecek desteklenen ayar dosyası bulunamadı.",
                    "GameLoop Performance",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var confirmation = MessageBox.Show(
                $"{files.Count} ayar dosyası yedeklenecek. Devam edilsin mi?",
                "Ayar yedeği oluştur",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirmation != MessageBoxResult.Yes)
            {
                return;
            }

            SetBusy(true, "Ayar dosyaları yedekleniyor...");
            var directory = await _backupService.CreateBackupAsync(files, _inventoryScanner.GetCurrentVersion());
            RefreshBackups();
            StatusText.Text = $"Yedek oluşturuldu: {directory}";
        }
        catch (Exception exception)
        {
            ShowError("Yedek oluşturulamadı.", exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void RestoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (BackupGrid.SelectedItem is not BackupSummary selected)
        {
            MessageBox.Show(
                "Önce geri yüklenecek bir yedek seç.",
                "GameLoop Performance",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (EnsureGameLoopStopped() is false)
        {
            return;
        }

        var currentVersion = _inventoryScanner.GetCurrentVersion();
        var versionNote = string.Equals(selected.GameLoopVersion, currentVersion, StringComparison.OrdinalIgnoreCase)
            ? $"Sürüm: {currentVersion}"
            : $"Yedek sürümü {selected.GameLoopVersion}, mevcut sürüm {currentVersion}. Yalnızca kullanıcı ayarları geri yüklenecek.";
        var confirmation = MessageBox.Show(
            $"{selected.FileCount} ayar dosyası mevcut dosyaların üzerine yazılabilir. Mevcut ayarlar ayrıca yedeklenecek.\n\n{versionNote}\n\nDevam edilsin mi?",
            "Ayar yedeğini geri yükle",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            SetBusy(true, "Yedek doğrulanıyor ve ayarlar geri yükleniyor...");
            var result = await _backupService.RestoreAsync(
                selected.Directory,
                currentVersion,
                overwriteExisting: true);
            RefreshBackups();
            var versionMessage = result.VersionChanged
                ? " GameLoop sürümü değişmiş; sadece izin verilen kullanıcı ayarları geri yüklendi."
                : "";
            var safetyMessage = result.SafetyBackupDirectory is null
                ? ""
                : $"\nMevcut ayarların güvenlik yedeği: {result.SafetyBackupDirectory}";
            StatusText.Text = $"{result.RestoredFiles} dosya geri yüklendi.{versionMessage}{safetyMessage}";
        }
        catch (Exception exception)
        {
            ShowError("Yedek geri yüklenemedi.", exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void RefreshBackupsButton_Click(object sender, RoutedEventArgs e) => RefreshBackups();

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        await CheckForUpdatesAsync(showUpToDate: true);
    }

    private async Task CheckForUpdatesAsync(bool showUpToDate)
    {
        try
        {
            SetBusy(true, "Güncellemeler denetleniyor...");
            var update = await _updateService.CheckAsync();
            if (update is null)
            {
                if (showUpToDate)
                {
                    StatusText.Text = "Uygulama güncel.";
                }

                return;
            }

            if (MessageBox.Show(
                    $"Yeni sürüm: {update.Version}. Güncelleme indirilecek, doğrulanacak ve uygulama yeniden başlatılacak. Devam edilsin mi?",
                    "Güncelleme bulundu", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                StatusText.Text = "Güncelleme iptal edildi.";
                return;
            }

            StatusText.Text = "Güncelleme indiriliyor ve doğrulanıyor...";
            var executable = await _updateService.DownloadAsync(update);
            UpdateService.StartWorker(executable);
            SetBusy(false);
            Close();
        }
        catch (Exception exception)
        {
            ShowError("Güncelleme yapılamadı.", exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task InitializeAsync()
    {
        SetBusy(true, "GameLoop ve Windows ayarları hazırlanıyor...");
        if (HasPendingSettings)
        {
            try
            {
                await RestoreAllSettingsAsync();
                RestoreSettingsButton.IsEnabled = false;
                StatusText.Text = "Önceki uygulama oturumundan kalan ayarlar geri yüklendi.";
            }
            catch (Exception exception)
            {
                _recoveryBlocked = HasPendingSettings;
                ShowError("Önceki oturumun ayarları geri yüklenemedi.", exception);
            }
        }

        await LoadPowerPlansAsync();
        await LoadGlsuiteStatusAsync();
        LoadLaunchPaths();
        SetBusy(false);
        await ScanAsync();
        UpdatePerformanceMetrics();
        _metricsTimer.Start();
        await CheckForUpdatesAsync(showUpToDate: false);
        await LoadOrScanGameFilesAsync();
    }

    private async Task LoadGlsuiteStatusAsync()
    {
        try
        {
            await Task.Run(() =>
            {
                var mode = _glsuiteService.ReadRendererMode();
                var frame = _glsuiteService.ReadFrameGeneration();
                var temperatures = _glsuiteService.ReadTemperatures();
                Dispatcher.BeginInvoke(() =>
                {
                    RendererModeStatusText.Text = $"Kayıtlı işleme modu: {mode}.";
                    var selected = RendererModeComboBox.Items
                        .OfType<System.Windows.Controls.ComboBoxItem>()
                        .FirstOrDefault(item => item.Content?.ToString() == mode);
                    if (selected is not null)
                        RendererModeComboBox.SelectedItem = selected;

                    FrameGenerationCheckBox.IsChecked = frame.On;
                    if (frame.Mode is GLPerfomanceSuite.Core.GameLoopFrameGenMode frameMode)
                        FrameGenerationModeComboBox.SelectedItem = frameMode;
                    FrameGenerationLowLatencyCheckBox.IsChecked = frame.LowLatency;
                    FrameGenerationStatusText.Text =
                        frame.On
                            ? $"Aktif: {frame.Mode}, düşük gecikme {(frame.LowLatency ? "açık" : "kapalı")}."
                            : "Kapalı.";

                    if (temperatures.Cpu is double cpu)
                        StatusText.Text = $"CPU sıcaklığı: {cpu:F1} °C.";
                    else if (!string.IsNullOrWhiteSpace(temperatures.Reason))
                        StatusText.Text = $"CPU sıcaklığı okunamadı: {temperatures.Reason}";
                });
            });
        }
        catch (Exception exception)
        {
            RendererModeStatusText.Text = $"İşleme modu okunamadı: {exception.Message}";
            FrameGenerationStatusText.Text = $"Frame Generation okunamadı: {exception.Message}";
        }
    }

    private async void LaunchGameButton_Click(object sender, RoutedEventArgs e) => await LaunchAsync(directGame: false);

    private async void LaunchPubgButton_Click(object sender, RoutedEventArgs e) => await LaunchAsync(directGame: true);

    private async Task LaunchAsync(bool directGame)
    {
        if (_recoveryBlocked)
        {
            MessageBox.Show(
                "Önceki ayar yedeği geri yüklenmeden yeni bir oturum başlatılamaz.",
                "Ayar kurtarma gerekli",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (!EnsureGameLoopStopped())
        {
            return;
        }

        int resolutionWidth;
        int resolutionHeight;
        int resolutionDpi;
        try
        {
            resolutionWidth = ParseResolutionInput(ResolutionWidthTextBox.Text, 640, 7680, "Genişlik");
            resolutionHeight = ParseResolutionInput(ResolutionHeightTextBox.Text, 480, 4320, "Yükseklik");
            resolutionDpi = ParseResolutionInput(ResolutionDpiTextBox.Text, 100, 1000, "DPI");
        }
        catch (ArgumentException exception)
        {
            MessageBox.Show(exception.Message, "GameLoop görüntü ayarı", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            if (directGame && !HasValidGameShortcut() && !SelectGameShortcut())
            {
                return;
            }
        }
        catch (Exception exception)
        {
            ShowError("Oyun kısayolu seçilemedi.", exception);
            return;
        }

        if (PowerPlanComboBox.SelectedItem is not PowerPlan plan ||
            GpuPreferenceComboBox.SelectedItem is not GpuPreferenceOption gpuPreference ||
            (!directGame && LaunchPathComboBox.SelectedItem is not string))
        {
            MessageBox.Show(
                "Başlatmadan önce Windows güç planı ve GameLoop çalıştırılabilir dosyasını seç.",
                "GameLoop Performance",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var launchPath = directGame ? _gameShortcutPath! : (string)LaunchPathComboBox.SelectedItem;
        var executables = _inventoryScanner.GetGameLoopExecutables();
        if (executables.Count == 0)
        {
            MessageBox.Show(
                "GameLoop kurulumunda uygun çalıştırılabilir dosya bulunamadı.",
                "GameLoop Performance",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var nvidiaExecutables = executables
            .Where(static path => new[] { "GameLoop.exe", "GameLoopVm.exe", "GLABoxHeadless.exe" }
                .Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
            .ToArray();
        if (NvidiaProfileCheckBox.IsChecked == true &&
            (nvidiaExecutables.Length == 0 ||
             NvidiaTextureQualityComboBox.SelectedItem is not NvidiaProfileOption ||
             NvidiaVSyncComboBox.SelectedItem is not NvidiaProfileOption))
        {
            MessageBox.Show(
                "NVIDIA profil ayarı için GameLoop uygulaması ve geçerli doku/VSync değerleri seçilmelidir.",
                "GameLoop NVIDIA profili",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }
        var textureQuality = NvidiaTextureQualityComboBox.SelectedItem as NvidiaProfileOption;
        var verticalSync = NvidiaVSyncComboBox.SelectedItem as NvidiaProfileOption;

        if (MessageBox.Show(
                $"\"{plan.Name}\" güç planı, Windows Oyun Modu ve \"{gpuPreference.Name}\" GPU tercihi {executables.Count} GameLoop .exe dosyası için uygulanacak. {(NvidiaProfileCheckBox.IsChecked == true ? $"{nvidiaExecutables.Length} GameLoop NVIDIA uygulamasının sürücü profiline doku: {textureQuality!.Name}, VSync: {verticalSync!.Name} yazılacak." : "")} {(directGame ? "Seçilen oyun kısayolu açılacak; GameLoop altyapısı ve gerekirse penceresi çalışacaktır." : "GameLoop başlatılacak.")}{(HighPriorityCheckBox.IsChecked == true ? " OpenGL/Vulkan DLL kullanan işlemler yüksek öncelik için izlenecek." : "")}{(ProcessorCountComboBox.SelectedItem is ProcessorCountOption { Count: int processorCount } ? $" GameLoop işlemleri {processorCount} mantıksal işlemciyle sınırlandırılacak." : "")} Uygulamayı kapatınca önceki ayarlar geri yüklenecek.\n\nDevam edilsin mi?",
                "PUBG Mobile Beta için başlat",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            SetBusy(true, "Ayarlar yedekleniyor ve uygulanıyor...");
            await _optimizationService.ApplyPowerPlanAsync(plan.Id);
            _optimizationService.ApplyWindowsGameMode();
            _optimizationService.ApplyGpuPreference(executables, gpuPreference.Value);
            _optimizationService.ApplyEmulatorResolution(resolutionWidth, resolutionHeight, resolutionDpi);
            var displayFps = DisplayFpsComboBox.SelectedItem is int fps ? fps : 60;
            var glsuiteDisplay = await Task.Run(() =>
                _glsuiteService.ApplyDisplay(
                    resolutionWidth,
                    resolutionHeight,
                    displayFps));
            StatusText.Text = $"GLSuite görüntü ayarı doğrulandı: {glsuiteDisplay.Resolution}";
            if (NvidiaProfileCheckBox.IsChecked == true)
            {
                var snapshots = _optimizationService.ApplyNvidiaProfileSettings(
                    nvidiaExecutables, textureQuality!.Value, verticalSync!.Value);
                NvidiaProfileStatusText.Text =
                    $"NVIDIA DRS profillerine doku: {textureQuality.Name}, VSync: {verticalSync.Name} yazıldı ({snapshots.Count / 2} profil). Kapatınca geri alınacak.";
            }

            Process? process;
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = launchPath,
                    UseShellExecute = true
                };
                if (!directGame)
                {
                    startInfo.WorkingDirectory = Path.GetDirectoryName(launchPath)!;
                }

                process = Process.Start(startInfo);
            }
            catch (System.ComponentModel.Win32Exception exception) when (exception.NativeErrorCode == 1223)
            {
                throw new InvalidOperationException(
                    "GameLoop için Windows yönetici izni onaylanmadı; ayarlar geri alınacak.", exception);
            }
            if (process is null && !directGame)
            {
                throw new InvalidOperationException("GameLoop başlatılamadı.");
            }

            process?.Dispose();
            if (HighPriorityCheckBox.IsChecked == true ||
                ProcessorCountComboBox.SelectedItem is ProcessorCountOption { Count: not null })
            {
                StartPriorityMonitoring(executables);
            }

            RestoreSettingsButton.IsEnabled = HasPendingSettings;
            CurrentPowerPlanText.Text = $"Etkin güç planı: {plan.Name} · GameLoop çözünürlük isteği: {resolutionWidth} x {resolutionHeight} @ {resolutionDpi} DPI";
            StatusText.Text = directGame
                ? "Oyun kısayolu Windows'a gönderildi. Oyunun açıldığı doğrulanmadı; GameLoop altyapısı veya penceresi açılabilir."
                : "GameLoop başlatıldı. PUBG Mobile Beta'yı emülatör içinden aç; bu pencere kapanınca önceki Windows ayarları geri yüklenir.";
            GameLoopStatusText.Text = directGame ? "Başlatma isteği gönderildi" : "GameLoop başlatıldı";
        }

        catch (Exception exception)
        {
            var message = exception;
            if (HasPendingSettings || _priorityMonitoring)
            {
                try
                {
                    await RestoreAllSettingsAsync();
                    _recoveryBlocked = false;
                    RestoreSettingsButton.IsEnabled = false;
                    await LoadPowerPlansAsync();
                }
                catch (Exception restoreException)
                {
                    message = new AggregateException(exception, restoreException);
                    _recoveryBlocked = HasPendingSettings;
                    RestoreSettingsButton.IsEnabled = true;
                }
            }

            ShowError("GameLoop ayarlarla başlatılamadı.", message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void BrowseShortcutButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SelectGameShortcut();
        }
        catch (Exception exception)
        {
            ShowError("Oyun kısayolu kaydedilemedi.", exception);
        }
    }

    private bool SelectGameShortcut()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "GameLoop'un PUBG Mobile Beta kısayolunu seç",
            Filter = "Windows kısayolu (*.lnk)|*.lnk",
            CheckFileExists = true,
            DereferenceLinks = false,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        };
        if (dialog.ShowDialog(this) != true)
        {
            return false;
        }

        var path = Path.GetFullPath(dialog.FileName);
        if (!string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Yalnızca Windows .lnk kısayolu seçilebilir.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_gameShortcutStatePath)!);
        File.WriteAllText(_gameShortcutStatePath, path);
        _gameShortcutPath = path;
        UpdateGameShortcutDisplay();
        return true;
    }

    private void LoadGameShortcut()
    {
        try
        {
            if (File.Exists(_gameShortcutStatePath))
            {
                _gameShortcutPath = File.ReadAllText(_gameShortcutStatePath).Trim();
            }

            if (!HasValidGameShortcut())
            {
                var discovered = _inventoryScanner.GetPubgShortcuts();
                if (discovered.Count == 1)
                {
                    _gameShortcutPath = discovered[0];
                    Directory.CreateDirectory(Path.GetDirectoryName(_gameShortcutStatePath)!);
                    File.WriteAllText(_gameShortcutStatePath, _gameShortcutPath);
                }
                else if (discovered.Count > 1)
                {
                    GameShortcutStatusText.Text =
                        $"{discovered.Count} PUBG kısayolu bulundu; başlatmak için doğru Beta kısayolunu seç.";
                    return;
                }
            }

            UpdateGameShortcutDisplay();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            GameShortcutStatusText.Text = $"Oyun kısayolu okunamadı: {exception.Message}";
        }
    }

    private bool HasValidGameShortcut() =>
        !string.IsNullOrWhiteSpace(_gameShortcutPath) &&
        string.Equals(Path.GetExtension(_gameShortcutPath), ".lnk", StringComparison.OrdinalIgnoreCase) &&
        File.Exists(_gameShortcutPath);

    private void LoadEmulatorResolution()
    {
        try
        {
            var current = _optimizationService.GetEmulatorResolution();
            if (current is null)
            {
                EmulatorResolutionStatusText.Text = "Kayıtlı özel çözünürlük bulunamadı; seçilen değer GameLoop'a başlatmadan önce yazılır.";
                return;
            }

            var option = EmulatorResolutionOption.Available.FirstOrDefault(candidate =>
                candidate.Width == current.Value.Width &&
                candidate.Height == current.Value.Height &&
                candidate.Dpi == current.Value.Dpi);
            EmulatorResolutionComboBox.SelectedItem = option ?? EmulatorResolutionOption.Available[^1];

            ResolutionWidthTextBox.Text = current.Value.Width.ToString(System.Globalization.CultureInfo.InvariantCulture);
            ResolutionHeightTextBox.Text = current.Value.Height.ToString(System.Globalization.CultureInfo.InvariantCulture);
            ResolutionDpiTextBox.Text = current.Value.Dpi.ToString(System.Globalization.CultureInfo.InvariantCulture);
            EmulatorResolutionStatusText.Text =
                $"Kayıtlı GameLoop isteği: {current.Value.Width} x {current.Value.Height} @ {current.Value.Dpi} DPI.";
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or InvalidDataException)
        {
            EmulatorResolutionStatusText.Text = $"GameLoop çözünürlüğü okunamadı: {exception.Message}";
        }
    }

    private void ResolutionPresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag })
        {
            return;
        }

        var option = EmulatorResolutionOption.Available.FirstOrDefault(
            candidate => $"{candidate.Width}x{candidate.Height}" == tag);
        if (option is not null)
        {
            EmulatorResolutionComboBox.SelectedItem = option;
        }
    }

    private async void ReadGlSuiteDisplayButton_Click(object sender, RoutedEventArgs e)
    {
        ReadGlSuiteDisplayButton.IsEnabled = false;
        try
        {
            var display = await Task.Run(() =>
                GLPerfomanceSuite.Core.GameLoopPubgStore.OpenForCurrentUser().Read()
                ?? throw new InvalidOperationException("GameLoop ayarları bulunamadı."));
            GlSuiteDisplayStatusText.Text =
                $"GameLoop: {display.ResolutionLabel} · FPS sınırı: {display.FrameRate}.";
        }
        catch (Exception exception)
        {
            GlSuiteDisplayStatusText.Text = $"GameLoop ayarları okunamadı: {exception.Message}";
        }
        finally
        {
            ReadGlSuiteDisplayButton.IsEnabled = true;
        }
    }

    private async void ApplyPubgGraphicsButton_Click(object sender, RoutedEventArgs e)
    {
        if (MatchFpsComboBox.SelectedItem is not GLPerfomanceSuite.Core.PubgFramePreset matchFps ||
            LobbyFpsComboBox.SelectedItem is not GLPerfomanceSuite.Core.PubgFramePreset lobbyFps ||
            MatchQualityComboBox.SelectedItem is not GLPerfomanceSuite.Core.PubgVideoQuality matchQuality ||
            LobbyQualityComboBox.SelectedItem is not GLPerfomanceSuite.Core.PubgVideoQuality lobbyQuality)
        {
            MessageBox.Show("Önce maç ve lobi FPS/grafik değerlerini seç.", "PUBG ön ayarı",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!EnsureGameLoopStopped())
            return;

        if (MessageBox.Show(
                "PUBG grafik ve FPS kayıtları GLSuite yedeğiyle değiştirilecek. Devam edilsin mi?",
                "PUBG ön ayarı",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        ApplyPubgGraphicsButton.IsEnabled = false;
        try
        {
            await Task.Run(() => _glsuiteService.ApplyPubgGraphics(
                matchFps, lobbyFps, matchQuality, lobbyQuality));
            PubgGraphicsStatusText.Text =
                $"Uygulandı ve doğrulandı: maç FPS {matchFps}, lobi FPS {lobbyFps}, " +
                $"maç kalite {matchQuality}, lobi kalite {lobbyQuality}.";
        }
        catch (Exception exception)
        {
            PubgGraphicsStatusText.Text = $"PUBG ayarları uygulanamadı: {exception.Message}";
            ShowError("PUBG ön ayarı uygulanamadı.", exception);
        }
        finally
        {
            ApplyPubgGraphicsButton.IsEnabled = true;
        }
    }

    private async void ApplyFrameGenerationButton_Click(object sender, RoutedEventArgs e)
    {
        if (FrameGenerationModeComboBox.SelectedItem is not GLPerfomanceSuite.Core.GameLoopFrameGenMode mode)
            return;
        if (!EnsureGameLoopStopped())
            return;

        if (MessageBox.Show(
                "Frame Generation ayarı GameLoop kayıtlarında GLSuite yedeğiyle değiştirilecek. Devam edilsin mi?",
                "Frame Generation",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        ApplyFrameGenerationButton.IsEnabled = false;
        try
        {
            await Task.Run(() => _glsuiteService.ApplyFrameGeneration(
                FrameGenerationCheckBox.IsChecked == true,
                mode,
                FrameGenerationLowLatencyCheckBox.IsChecked == true,
                50,
                true,
                true));
            StatusText.Text = "Frame Generation ayarı GLSuite yedeğiyle uygulandı.";
        }
        catch (Exception exception)
        {
            ShowError("Frame Generation uygulanamadı.", exception);
        }
        finally
        {
            ApplyFrameGenerationButton.IsEnabled = true;
        }
    }

    private async void ApplyRendererModeButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = RendererModeComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem;
        var mode = selected?.Content?.ToString();
        if (mode is not ("Oto" or "OpenGL" or "Vulkan"))
            return;
        if (!EnsureGameLoopStopped())
            return;

        if (MessageBox.Show(
                $"{mode} işleme modu GameLoop kayıtlarına uygulanacak. Devam edilsin mi?",
                "İşleme modu",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        ApplyRendererModeButton.IsEnabled = false;
        try
        {
            await Task.Run(() => _glsuiteService.ApplyRendererMode(mode));
            StatusText.Text = $"{mode} işleme modu uygulandı.";
        }
        catch (Exception exception)
        {
            ShowError("İşleme modu uygulanamadı.", exception);
        }
        finally
        {
            ApplyRendererModeButton.IsEnabled = true;
        }
    }

    private async void ReadPubgGraphicsButton_Click(object sender, RoutedEventArgs e)
    {
        ReadPubgGraphicsButton.IsEnabled = false;
        try
        {
            var graphics = await Task.Run(() =>
            {
                var installation = GLPerfomanceSuite.Core.GameLoopDiscovery.Detect()
                    ?? throw new InvalidOperationException("GameLoop kurulumu bulunamadı.");
                return new GLPerfomanceSuite.Core.PubgGraphicsStore(installation).Read()
                    ?? throw new InvalidOperationException("PUBG ayarları bulunamadı.");
            });
            PubgGraphicsStatusText.Text =
                $"Maç grafik kodu: {graphics.MatchQuality} · Maç FPS kodu: {graphics.MatchFps} · " +
                $"Lobi grafik kodu: {graphics.LobbyQuality} · Lobi FPS kodu: {graphics.LobbyFps} " +
                "(bunlar FPS ölçümü değildir).";
        }
        catch (Exception exception)
        {
            PubgGraphicsStatusText.Text = $"PUBG ayarları okunamadı: {exception.Message}";
        }
        finally
        {
            ReadPubgGraphicsButton.IsEnabled = true;
        }
    }

    private void EmulatorResolutionComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (EmulatorResolutionComboBox.SelectedItem is not EmulatorResolutionOption option ||
            option.Width <= 0 || option.Height <= 0 || option.Dpi <= 0 ||
            ResolutionWidthTextBox is null || ResolutionHeightTextBox is null || ResolutionDpiTextBox is null)
        {
            return;
        }

        ResolutionWidthTextBox.Text = option.Width.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ResolutionHeightTextBox.Text = option.Height.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ResolutionDpiTextBox.Text = option.Dpi.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static int ParseResolutionInput(string input, int minimum, int maximum, string label)
    {
        if (!int.TryParse(input, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var value) ||
            value < minimum || value > maximum)
        {
            throw new ArgumentException($"{label} değeri {minimum} ile {maximum} arasında tam sayı olmalı.");
        }

        return value;
    }

    private void UpdateGameShortcutDisplay()
    {
        GameShortcutIcon.Source = null;
        GameShortcutIcon.Visibility = Visibility.Collapsed;
        GameIconPlaceholder.Visibility = Visibility.Visible;
        if (!HasValidGameShortcut())
        {
            GameShortcutStatusText.Text = "Kaydedilen oyun kısayolu bulunamadı; yeniden seç.";
            return;
        }

        GameShortcutStatusText.Text = $"Seçilen kısayol: {_gameShortcutPath}";
        try
        {
            GameShortcutIcon.Source = ShortcutIconService.Read(_gameShortcutPath!);
            GameShortcutIcon.Visibility = Visibility.Visible;
            GameIconPlaceholder.Visibility = Visibility.Collapsed;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or
                                           ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            GameShortcutStatusText.Text += $"\nKısayol simgesi okunamadı: {exception.Message}";
        }
    }

    private async void RestoreSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!HasPendingSettings && !_priorityMonitoring)
        {
            RestoreSettingsButton.IsEnabled = false;
            StatusText.Text = "Geri alınacak değişiklik yok.";
            return;
        }

        if (MessageBox.Show(
                "İşlem önceliği ve işlemci ataması izleme durdurulacak; önceki işlem ayarları, güç planı, Windows Oyun Modu ve GPU tercihleri geri yüklenecek. Devam edilsin mi?",
                "Değişiklikleri geri al",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            SetBusy(true, "Önceki sistem ayarları geri yükleniyor...");
            await RestoreAllSettingsAsync();
            RestoreSettingsButton.IsEnabled = false;
            await LoadPowerPlansAsync();
            InventoryGrid.ItemsSource = await Task.Run(_inventoryScanner.Scan);
            _recoveryBlocked = false;
            StatusText.Text = "Kaydedilen işlemci/öncelik ve Windows ayarları geri yüklendi.";
        }
        catch (Exception exception)
        {
            _recoveryBlocked = HasPendingSettings;
            ShowError("Bazı ayarlar geri yüklenemedi.", exception);
            RestoreSettingsButton.IsEnabled = HasPendingSettings || _priorityMonitoring;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private bool HasPendingSettings =>
        _optimizationService.HasPendingChanges ||
        _priorityService.HasPendingChanges ||
        _affinityService.HasPendingChanges;

    private void StartPriorityButton_Click(object sender, RoutedEventArgs e)
    {
        if (_recoveryBlocked)
        {
            MessageBox.Show("Önceki ayarlar geri yüklenmeden yeni izleme başlatılamaz.",
                "Ayar kurtarma gerekli", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var executables = _inventoryScanner.GetGameLoopExecutables();
            if (executables.Count == 0)
            {
                throw new InvalidOperationException("İzlenecek GameLoop çalıştırılabilir dosyası bulunamadı.");
            }

            if (HighPriorityCheckBox.IsChecked != true &&
                ProcessorCountComboBox.SelectedItem is not ProcessorCountOption { Count: not null })
            {
                throw new InvalidOperationException(
                    "Önce yüksek öncelik izlemeyi veya mantıksal işlemci sayısı seçimini etkinleştir.");
            }

            StartPriorityMonitoring(executables);
        }
        catch (Exception exception)
        {
            ShowError("İşlem önceliği izleme başlatılamadı.", exception);
        }
    }

    private void StartPriorityMonitoring(IReadOnlyCollection<string> executables)
    {
        _priorityExecutables = executables;
        _monitoredProcessorCount =
            (ProcessorCountComboBox.SelectedItem as ProcessorCountOption)?.Count;
        _monitoredHighPriority = HighPriorityCheckBox.IsChecked == true;
        _priorityMonitoring = true;
        _priorityTimer.Start();
        StartPriorityButton.IsEnabled = false;
        HighPriorityCheckBox.IsEnabled = false;
        ProcessorCountComboBox.IsEnabled = false;
        RestoreSettingsButton.IsEnabled = true;
        PriorityStatusText.Text = "Seçilen GameLoop işlem ayarları aranıyor...";
        _ = ScanProcessPriorityAsync();
    }

    private async Task ScanProcessPriorityAsync()
    {
        if (!_priorityMonitoring || _priorityTask is { IsCompleted: false })
        {
            return;
        }

        var executables = _priorityExecutables;
        var processorCount = _monitoredProcessorCount;
        var applyHighPriority = _monitoredHighPriority;
        var task = Task.Run(() =>
        {
            var results = new List<string>();
            if (applyHighPriority)
            {
                results.Add(_priorityService.Apply(executables));
            }

            if (processorCount is int count)
            {
                results.Add(_affinityService.Apply(count, executables));
            }

            return string.Join(Environment.NewLine, results);
        });
        _priorityTask = task;
        try
        {
            var result = await task;
            if (_priorityMonitoring)
            {
                PriorityStatusText.Text = result;
                RestoreSettingsButton.IsEnabled = !_isBusy && (HasPendingSettings || _priorityMonitoring);
            }
        }
        catch (Exception exception)
        {
            _priorityTimer.Stop();
            _priorityMonitoring = false;
            _recoveryBlocked = HasPendingSettings;
            PriorityStatusText.Text = $"GameLoop işlem ayarı izleme durduruldu: {exception.Message}";
            SetBusy(_isBusy);
        }
        finally
        {
            if (ReferenceEquals(_priorityTask, task))
            {
                _priorityTask = null;
            }
        }
    }

    private async Task RestoreAllSettingsAsync()
    {
        _priorityMonitoring = false;
        _priorityTimer.Stop();
        _monitoredProcessorCount = null;
        _monitoredHighPriority = false;
        if (_priorityTask is { } task)
        {
            try
            {
                await task;
            }
            catch (Exception exception)
            {
                PriorityStatusText.Text = $"İzleme hatası: {exception.Message}";
            }
        }

        var errors = new List<Exception>();
        try
        {
            _priorityService.Restore();
        }
        catch (Exception exception)
        {
            errors.Add(exception);
        }

        try
        {
            _affinityService.Restore();
        }
        catch (Exception exception)
        {
            errors.Add(exception);
        }

        if (_optimizationService.HasPendingChanges)
        {
            try
            {
                await _optimizationService.RestorePreviousSettingsAsync();
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }
        }

        if (errors.Count != 0)
        {
            throw new AggregateException("Bazı ayarlar geri yüklenemedi.", errors);
        }

        PriorityStatusText.Text = "GameLoop işlem ayarları izlenmiyor.";
    }

    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        if (_isBusy)
        {
            e.Cancel = true;
            StatusText.Text = "İşlem sürüyor; kapatmadan önce tamamlanmasını bekle.";
            return;
        }

        if (_screenRecordingService.IsRecording)
        {
            e.Cancel = true;
            if (_closeRestoreInProgress)
            {
                return;
            }

            _closeRestoreInProgress = true;
            SetBusy(true, "Ekran kaydı durduruluyor...");
            try
            {
                await StopRecordingForCloseAsync();
                _closeRestoreInProgress = false;
                SetBusy(false);
                Close();
            }
            catch (Exception exception)
            {
                _closeRestoreInProgress = false;
                SetBusy(false);
                ShowError("Ekran kaydı durdurulamadı; uygulama açık bırakıldı.", exception);
            }
            return;
        }

        if (!HasPendingSettings && !_priorityMonitoring && _priorityTask is null)
        {
            return;
        }

        e.Cancel = true;
        if (_closeRestoreInProgress)
        {
            return;
        }

        _closeRestoreInProgress = true;
        SetBusy(true, "Uygulama kapanmadan önce ayarlar geri yükleniyor...");
        try
        {
            await RestoreAllSettingsAsync();
            _allowClose = true;
            Close();
        }
        catch (Exception exception)
        {
            _closeRestoreInProgress = false;
            SetBusy(false);
            ShowError("Ayarlar geri yüklenemedi; uygulama açık bırakıldı.", exception);
        }
    }

    private async void CleanTempButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureGameLoopStopped())
        {
            return;
        }

        try
        {
            SetBusy(true, "Eski GameLoop geçici dosyaları taranıyor...");
            var now = DateTime.UtcNow;
            var minimumAge = TimeSpan.FromDays(7);
            var candidates = await Task.Run(() => _tempCleanupService.FindStaleFiles(now, minimumAge));
            if (candidates.Count == 0)
            {
                StatusText.Text = "7 günden eski, temizlenebilir geçici dosya bulunamadı.";
                return;
            }

            var totalBytes = candidates.Sum(static candidate => candidate.Length);
            if (MessageBox.Show(
                    $"{candidates.Count} geçici dosya ({FormatBytes(totalBytes)}) silinecek. GameLoop kurulum dosyaları ve kullanıcı ayarları etkilenmez.\n\nDevam edilsin mi?",
                    "Geçici dosyaları temizle",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                return;
            }

            var result = await Task.Run(
                () => _tempCleanupService.DeleteStaleFilesAsync(candidates, now, minimumAge));
            var errorDetails = result.Errors.Count == 0
                ? ""
                : $"\nTemizlenemeyen dosyalar:\n{string.Join(Environment.NewLine, result.Errors)}";
            StatusText.Text = $"{result.DeletedFiles} dosya silindi ({FormatBytes(result.DeletedBytes)}).{errorDetails}";
        }
        catch (Exception exception)
        {
            ShowError("Geçici dosyalar temizlenemedi.", exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task ScanAsync()
    {
        try
        {
            SetBusy(true, "GameLoop kayıtları taranıyor...");
            var rows = await Task.Run(_inventoryScanner.Scan);
            InventoryGrid.ItemsSource = rows;
            var found = rows.Count(static row =>
                row.Status.Contains("bulundu", StringComparison.OrdinalIgnoreCase));
            ScanSummary.Text = $"{rows.Count} kayıt incelendi, {found} bulundu.";
            StatusText.Text = "Tarama tamamlandı. Hiçbir sistem ayarı değiştirilmedi.";
        }
        catch (Exception exception)
        {
            ShowError("Tarama tamamlanamadı.", exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task LoadOrScanGameFilesAsync()
    {
        if (!File.Exists(_gameFileScanReportPath))
        {
            await ScanGameFilesAsync();
            return;
        }

        try
        {
            var json = await File.ReadAllTextAsync(_gameFileScanReportPath);
            _gameFileScanReport = JsonSerializer.Deserialize<GameFileScanReport>(json)
                ?? throw new InvalidDataException("Önceki oyun dosyası raporu boş veya bozuk.");
            DisplayGameFileScanReport(_gameFileScanReport);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            ShowError("Kaydedilmiş oyun dosyası raporu okunamadı; yeniden tarama başlatılabilir.", exception);
        }
    }

    private async void ScanGameFilesButton_Click(object sender, RoutedEventArgs e) =>
        await ScanGameFilesAsync();

    private void CancelGameFileScanButton_Click(object sender, RoutedEventArgs e) =>
        _gameFileScanCancellation?.Cancel();

    private async Task ScanGameFilesAsync()
    {
        if (_gameFileScanCancellation is not null)
        {
            return;
        }

        var cancellation = new CancellationTokenSource();
        _gameFileScanCancellation = cancellation;
        ScanGameFilesButton.IsEnabled = false;
        CancelGameFileScanButton.IsEnabled = true;
        ExportGameFileScanButton.IsEnabled = false;
        GameFileScanSummaryText.Text =
            "GameLoop klasörleri salt okunur taranıyor. Ayar/kayıt dosyaları açılmaz; yalnızca uygulama EXE sürüm kaynağı okunur. Tarama üç dakika ile sınırlandırılmıştır.";
        var progress = new Progress<GameFileScanProgress>(state =>
        {
            GameFileScanSummaryText.Text =
                $"{state.RootLabel} taranıyor · {state.FilesScanned:N0} dosya incelendi...";
        });

        try
        {
            var report = await Task.Run(
                () => _gameFileScanService.Scan(progress, cancellation.Token),
                cancellation.Token);
            await SaveGameFileScanReportAsync(report, cancellation.Token);
            _gameFileScanReport = report;
            DisplayGameFileScanReport(report);
            StatusText.Text = report.IsComplete
                ? "GameLoop oyun dosyalarının metadata taraması tamamlandı; veri dışarı gönderilmedi."
                : "Oyun dosyası taraması kısmi tamamlandı; rapordaki sınır/açıklamaya bak.";
        }
        catch (OperationCanceledException)
        {
            GameFileScanSummaryText.Text = "Tarama iptal edildi; önceki rapor değişmedi.";
        }
        catch (Exception exception)
        {
            ShowError("GameLoop oyun dosyaları taranamadı.", exception);
        }
        finally
        {
            _gameFileScanCancellation = null;
            cancellation.Dispose();
            ScanGameFilesButton.IsEnabled = true;
            CancelGameFileScanButton.IsEnabled = false;
            ExportGameFileScanButton.IsEnabled = _gameFileScanReport is not null;
        }
    }

    private async Task SaveGameFileScanReportAsync(
        GameFileScanReport report,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_gameFileScanReportPath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = $"{_gameFileScanReportPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var json = JsonSerializer.Serialize(report, GameFileScanJsonOptions);
            await File.WriteAllTextAsync(temporaryPath, json, cancellationToken);
            File.Move(temporaryPath, _gameFileScanReportPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private void DisplayGameFileScanReport(GameFileScanReport report)
    {
        var fileRows = report.ConfigurationFiles
            .Concat(report.LargestFiles)
            .GroupBy(static file => $"{file.RootLabel}\0{file.RelativePath}", StringComparer.OrdinalIgnoreCase)
            .Select(static group =>
            {
                var file = group.First();
                return group.Count() > 1 ? file with { Category = "Ayar/kayıt adayı ve büyük dosya" } : file;
            })
            .OrderBy(static file => file.RootLabel, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var extensionSummary = string.Join(", ", report.Extensions
            .Take(8)
            .Select(static extension =>
                $"{(string.IsNullOrWhiteSpace(extension.Extension) ? "(uzantısız)" : extension.Extension)}: {extension.FileCount:N0}"));
        var stopReason = string.IsNullOrWhiteSpace(report.StopReason) ? "" : $" · {report.StopReason}";
        var truncated = report.ConfigurationFilesTruncated ? " · Ayar dosyası listesi rapor sınırında kısaltıldı" : "";
        GameFileScanSummaryText.Text =
            $"{report.ScannedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm} · {report.TotalFiles:N0} dosya · {FormatBytes(report.TotalBytes)} · {(report.IsComplete ? "tam tarama" : "kısmi tarama")}{stopReason}{truncated}\nDosya türleri: {extensionSummary}";
        GameFileScanRootSummaryText.Text = string.Join(Environment.NewLine, report.Roots.Select(static root =>
            $"{root.RootLabel}: {root.Status} · {root.FileCount:N0} dosya · {FormatBytes(root.Bytes)}" +
            (root.Errors > 0 ? $" · {root.Errors} erişim hatası" : "")));
        GameFileScanGrid.ItemsSource = fileRows;
        ExportGameFileScanButton.IsEnabled = true;
    }

    private async void ExportGameFileScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_gameFileScanReport is null)
        {
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "GameLoop tarama raporunu dışa aktar",
            FileName = $"GameLoop-file-scan-{DateTime.Now:yyyyMMdd-HHmm}.json",
            Filter = "JSON raporu (*.json)|*.json",
            AddExtension = true,
            DefaultExt = ".json",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var json = JsonSerializer.Serialize(_gameFileScanReport, GameFileScanJsonOptions);
            await File.WriteAllTextAsync(dialog.FileName, json);
            StatusText.Text = "Rapor kaydedildi. İnceleyip istersen bu sohbete kendin ekleyebilirsin; uygulama otomatik gönderim yapmaz.";
        }
        catch (Exception exception)
        {
            ShowError("Oyun dosyası raporu kaydedilemedi.", exception);
        }
    }

    private IReadOnlyList<LaunchProfile> _launchProfiles = [];

    private void LoadLaunchProfiles()
    {
        try
        {
            _launchProfiles = _launchProfileStore.Load();
            LaunchProfileComboBox.ItemsSource = _launchProfiles;
            LaunchProfileComboBox.SelectedItem = _launchProfiles.FirstOrDefault();
        }
        catch (Exception exception)
        {
            ShowError("Başlatma profilleri yüklenemedi.", exception);
        }
    }

    private void SaveLaunchProfileButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PowerPlanComboBox.SelectedItem is not PowerPlan plan ||
                GpuPreferenceComboBox.SelectedItem is not GpuPreferenceOption gpu ||
                NvidiaTextureQualityComboBox.SelectedItem is not NvidiaProfileOption texture ||
                NvidiaVSyncComboBox.SelectedItem is not NvidiaProfileOption vsync)
            {
                throw new InvalidOperationException("Önce güç planı, GPU ve NVIDIA seçimlerini tamamla.");
            }

            var name = LaunchProfileNameTextBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("Profil adı boş olamaz.");
            }

            var profile = new LaunchProfile(
                name,
                plan.Id,
                gpu.Value,
                ParseResolutionInput(ResolutionWidthTextBox.Text, 640, 7680, "Genişlik"),
                ParseResolutionInput(ResolutionHeightTextBox.Text, 480, 4320, "Yükseklik"),
                ParseResolutionInput(ResolutionDpiTextBox.Text, 100, 1000, "DPI"),
                NvidiaProfileCheckBox.IsChecked == true,
                unchecked((int)texture.Value),
                unchecked((int)vsync.Value),
                HighPriorityCheckBox.IsChecked == true,
                LaunchPathComboBox.SelectedItem as string,
                _gameShortcutPath,
                (ProcessorCountComboBox.SelectedItem as ProcessorCountOption)?.Count);

            var updated = _launchProfiles
                .Where(existing => !string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase))
                .Append(profile)
                .OrderBy(existing => existing.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            _launchProfileStore.Save(updated);
            _launchProfiles = updated;
            LaunchProfileComboBox.ItemsSource = _launchProfiles;
            LaunchProfileComboBox.SelectedItem = profile;
            LaunchProfilePreviewText.Text = $"Profil kaydedildi: {name}";
            StatusText.Text = $"Başlatma profili kaydedildi: {name}";
        }
        catch (Exception exception)
        {
            ShowError("Başlatma profili kaydedilemedi.", exception);
        }
    }

    private void DeleteLaunchProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (LaunchProfileComboBox.SelectedItem is not LaunchProfile selected)
        {
            return;
        }

        if (MessageBox.Show(
                $"\"{selected.Name}\" profili silinsin mi?",
                "Profil sil",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        var updated = _launchProfiles
            .Where(profile => !string.Equals(profile.Name, selected.Name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        _launchProfileStore.Save(updated);
        _launchProfiles = updated;
        LaunchProfileComboBox.ItemsSource = _launchProfiles;
        LaunchProfileComboBox.SelectedItem = _launchProfiles.FirstOrDefault();
        StatusText.Text = $"Başlatma profili silindi: {selected.Name}";
    }

    private void LaunchProfileComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (LaunchProfileComboBox.SelectedItem is not LaunchProfile profile)
        {
            return;
        }

        LaunchProfileNameTextBox.Text = profile.Name;
        ResolutionWidthTextBox.Text = profile.ResolutionWidth.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ResolutionHeightTextBox.Text = profile.ResolutionHeight.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ResolutionDpiTextBox.Text = profile.ResolutionDpi.ToString(System.Globalization.CultureInfo.InvariantCulture);
        GpuPreferenceComboBox.SelectedItem = GpuPreferenceOption.Available.FirstOrDefault(option => option.Value == profile.GpuPreference);
        NvidiaProfileCheckBox.IsChecked = profile.NvidiaEnabled;
        NvidiaTextureQualityComboBox.SelectedItem = NvidiaProfileService.TextureQualityOptions
            .FirstOrDefault(option => unchecked((int)option.Value) == profile.NvidiaTextureQuality);
        NvidiaVSyncComboBox.SelectedItem = NvidiaProfileService.VSyncOptions
            .FirstOrDefault(option => unchecked((int)option.Value) == profile.NvidiaVSync);
        HighPriorityCheckBox.IsChecked = profile.HighPriority;
        ProcessorCountComboBox.SelectedItem = ProcessorCountComboBox.Items
            .OfType<ProcessorCountOption>()
            .FirstOrDefault(option => option.Count == profile.GameLoopProcessorCount)
            ?? ProcessorCountComboBox.Items
                .OfType<ProcessorCountOption>()
                .First();
        if (!string.IsNullOrWhiteSpace(profile.LaunchPath) && LaunchPathComboBox.ItemsSource is IReadOnlyList<string>)
        {
            LaunchPathComboBox.SelectedItem = profile.LaunchPath;
        }
        if (!string.IsNullOrWhiteSpace(profile.ShortcutPath))
        {
            _gameShortcutPath = profile.ShortcutPath;
            UpdateGameShortcutDisplay();
        }
        if (PowerPlanComboBox.ItemsSource is IReadOnlyList<PowerPlan> plans)
        {
            PowerPlanComboBox.SelectedItem = plans.FirstOrDefault(plan => plan.Id == profile.PowerPlanId);
        }
        LaunchProfilePreviewText.Text =
            $"{profile.Name}: {profile.ResolutionWidth} x {profile.ResolutionHeight} · {profile.ResolutionDpi} DPI · " +
            $"GPU {profile.GpuPreference} · NVIDIA {(profile.NvidiaEnabled ? "açık" : "kapalı")} · " +
            $"yüksek öncelik {(profile.HighPriority ? "açık" : "kapalı")} · " +
            $"işlemci {(profile.GameLoopProcessorCount is int count ? count.ToString() : "Windows varsayılanı")}";
    }

    private void LoadAppearance()
    {
        try
        {
            if (!File.Exists(_appearanceStatePath))
            {
                ApplyTheme("ember");
                CompactModeCheckBox.IsChecked = false;
                return;
            }

            var parts = File.ReadAllText(_appearanceStatePath).Split('|');
            ApplyTheme(parts.FirstOrDefault() ?? "ember");
            CompactModeCheckBox.IsChecked = parts.Length > 1 && parts[1] == "compact";
        }
        catch (Exception exception)
        {
            ShowError("Arayüz görünümü yüklenemedi.", exception);
        }
    }

    private void SaveAppearance()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_appearanceStatePath)!);
        var theme = (ThemeComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString() ?? "ember";
        var compact = CompactModeCheckBox.IsChecked == true ? "compact" : "standard";
        File.WriteAllText(_appearanceStatePath, $"{theme}|{compact}");
    }

    private void ThemeComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (ThemeComboBox.SelectedItem is not System.Windows.Controls.ComboBoxItem item)
        {
            return;
        }

        ApplyTheme(item.Tag?.ToString() ?? "ember");
        SaveAppearance();
    }

    private void CompactModeCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        var compact = CompactModeCheckBox.IsChecked == true;
        SidebarBorder.Width = compact ? 170 : double.NaN;
        SaveAppearance();
    }

    private void ApplyTheme(string theme)
    {
        var (background, sidebar, accent) = theme switch
        {
            "navy" => ("#08111F", "#101C2D", "#70A7FF"),
            "ocean" => ("#071A1C", "#0E292B", "#63D2C4"),
            _ => ("#180909", "#351313", "#FF7852")
        };
        Background = new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(background));
        SidebarBorder.Background = new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(sidebar));
        if (Resources["AccentBrush"] is System.Windows.Media.SolidColorBrush accentBrush)
        {
            accentBrush.Color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(accent);
        }

        foreach (var item in ThemeComboBox.Items.OfType<System.Windows.Controls.ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), theme, StringComparison.OrdinalIgnoreCase))
            {
                ThemeComboBox.SelectedItem = item;
                break;
            }
        }
    }

    public sealed record PerformanceHistoryRow(
        DateTimeOffset RecordedAt,
        string CpuText,
        string MemoryText);

    private void RefreshPerformanceHistory()
    {
        var points = _performanceHistoryStore.Load();
        PerformanceHistoryGrid.ItemsSource = points
            .Select(static point => new PerformanceHistoryRow(
                point.RecordedAt,
                point.CpuPercent is double cpu ? $"{cpu:0}%" : "Ölçülüyor...",
                $"{FormatBytes(point.MemoryUsedBytes)} / {FormatBytes(point.MemoryTotalBytes)}"))
            .Reverse()
            .ToList();
    }

    private void RefreshRecordingTargets()
    {
        try
        {
            var targets = ScreenRecordingService.GetTargets();
            RecordingTargetComboBox.ItemsSource = targets;
            RecordingTargetComboBox.SelectedItem =
                targets.FirstOrDefault(target =>
                    target.IsWindow && target.Name.Contains("GameLoop", StringComparison.OrdinalIgnoreCase)) ??
                targets.FirstOrDefault(target => !target.IsWindow) ??
                targets.FirstOrDefault();
        }
        catch (Exception exception)
        {
            ShowError("Pencere ve monitörler listelenemedi.", exception);
        }
    }

    private void RefreshRecordingTargetsButton_Click(object sender, RoutedEventArgs e) =>
        RefreshRecordingTargets();

    private void ChangeRecordingFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Ekran kayıt klasörünü seç",
            Multiselect = false,
            InitialDirectory = Directory.Exists(_recordingFolder)
                ? _recordingFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
        };
        if (dialog.ShowDialog(this) == true)
        {
            _recordingFolder = dialog.FolderName;
            RecordingFolderTextBox.Text = _recordingFolder;
        }
    }

    private void OpenRecordingFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_recordingFolder);
            Process.Start(new ProcessStartInfo
            {
                FileName = _recordingFolder,
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            ShowError("Kayıt klasörü açılamadı.", exception);
        }
    }

    private void InstallGlSuiteButton_Click(object sender, RoutedEventArgs e)
    {
        var setupPath = Path.Combine(AppContext.BaseDirectory, "Setup-GLSuite.ps1");
        if (!File.Exists(setupPath))
        {
            ShowError(
                "GLSuite kurulum dosyası bulunamadı.",
                new FileNotFoundException("Setup-GLSuite.ps1 yayın klasöründe yok.", setupPath));
            return;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{setupPath}\"",
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(startInfo)?.Dispose();
            StatusText.Text = "GLSuite kurulumu yönetici izniyle başlatıldı; tamamlanma durumu kurulum penceresinde gösterilir.";
        }
        catch (System.ComponentModel.Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            StatusText.Text = "GLSuite kurulumu için yönetici izni iptal edildi.";
        }
        catch (Exception exception)
        {
            ShowError("GLSuite kurulumu başlatılamadı.", exception);
        }
    }

    private void LaunchGlSuiteButton_Click(object sender, RoutedEventArgs e)
    {
        var installDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "GL Performance Suite");
        var executablePath = Path.Combine(installDirectory, "GLPerfomanceSuite.exe");
        if (!File.Exists(executablePath))
        {
            ShowError(
                "GL Performance Suite kurulu değil; önce GLSuite bileşenlerini kur.",
                new FileNotFoundException("GLPerfomanceSuite.exe kurulum klasöründe yok.", executablePath));
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = executablePath,
                WorkingDirectory = installDirectory,
                UseShellExecute = true
            })?.Dispose();
            StatusText.Text = "GL Performance Suite başlatıldı.";
        }
        catch (Exception exception)
        {
            ShowError("GL Performance Suite başlatılamadı.", exception);
        }
    }

    private void StartRecordingButton_Click(object sender, RoutedEventArgs e)
    {
        if (RecordingTargetComboBox.SelectedItem is not RecordingTarget target ||
            RecordingQualityComboBox.SelectedItem is not RecordingQuality quality)
        {
            MessageBox.Show("Önce kayıt alanı ve kaliteyi seç.", "Ekran kaydı",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var mode = (RecordingAudioComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?
            .Tag?.ToString() ?? "both";
        var outputPath = Path.Combine(
            _recordingFolder,
            $"GameLoopPerformance-{DateTime.Now:yyyyMMdd-HHmmss}.avi");
        var options = new RecordingOptions(
            target,
            quality,
            mode is "both" or "system",
            mode is "both" or "microphone",
            SystemAudioLevelSlider.Value / 100d,
            MicrophoneLevelSlider.Value / 100d,
            outputPath);

        try
        {
            _screenRecordingService.Start(options);
            StartRecordingButton.IsEnabled = false;
            StopRecordingButton.IsEnabled = true;
            RecordingTargetComboBox.IsEnabled = false;
            RecordingQualityComboBox.IsEnabled = false;
            RecordingAudioComboBox.IsEnabled = false;
            SystemAudioLevelSlider.IsEnabled = false;
            MicrophoneLevelSlider.IsEnabled = false;
            RefreshRecordingTargetsButton.IsEnabled = false;
            RecordingStatusText.Text = $"Kayıt başladı · {target.Name} · {quality.Name}";
            StatusText.Text = $"Ekran kaydı başladı: {outputPath}";
        }
        catch (Exception exception)
        {
            ShowError("Ekran kaydı başlatılamadı.", exception);
        }
    }

    private async void StopRecordingButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            StopRecordingButton.IsEnabled = false;
            RecordingStatusText.Text = "Kayıt dosyası tamamlanıyor...";
            var outputPath = await _screenRecordingService.StopAsync();
            RecordingStatusText.Text = $"Kayıt tamamlandı: {outputPath}";
            StatusText.Text = RecordingStatusText.Text;
        }
        catch (Exception exception)
        {
            ShowError("Ekran kaydı durdurulamadı.", exception);
        }
        finally
        {
            StartRecordingButton.IsEnabled = true;
            StopRecordingButton.IsEnabled = false;
            RecordingTargetComboBox.IsEnabled = true;
            RecordingQualityComboBox.IsEnabled = true;
            RecordingAudioComboBox.IsEnabled = true;
            SystemAudioLevelSlider.IsEnabled = true;
            MicrophoneLevelSlider.IsEnabled = true;
            RefreshRecordingTargetsButton.IsEnabled = true;
        }
    }

    private async Task StopRecordingForCloseAsync()
    {
        if (!_screenRecordingService.IsRecording)
        {
            return;
        }

        await _screenRecordingService.StopAsync();
    }

    private async Task LoadPowerPlansAsync()
    {
        try
        {
            var plans = await _optimizationService.GetPowerPlansAsync();
            PowerPlanComboBox.ItemsSource = plans;
            var activePlanId = await _optimizationService.GetActivePowerPlanIdAsync();
            CurrentPowerPlanText.Text =
                $"Etkin güç planı: {plans.FirstOrDefault(plan => plan.Id == activePlanId)?.Name ?? activePlanId.ToString()}";
            PowerPlanComboBox.SelectedItem =
                plans.FirstOrDefault(static plan => plan.Id == new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c")) ??
                plans.FirstOrDefault(static plan =>
                    plan.Name.Contains("yüksek performans", StringComparison.OrdinalIgnoreCase) ||
                    plan.Name.Contains("high performance", StringComparison.OrdinalIgnoreCase)) ??
                plans.FirstOrDefault();
        }
        catch (Exception exception)
        {
            CurrentPowerPlanText.Text = "Etkin güç planı okunamadı.";
            ShowError("Windows güç planları yüklenemedi.", exception);
        }
    }

    private void LoadLaunchPaths()
    {
        try
        {
            var paths = _inventoryScanner.GetLaunchableExecutables();
            LaunchPathComboBox.ItemsSource = paths;
            var currentVersion = _inventoryScanner.GetCurrentVersion();
            GameLoopVersionText.Text = currentVersion == "unknown" ? "Sürüm algılanamadı" : currentVersion;
            GameLoopStatusText.Text = paths.Count == 0 ? "GameLoop bulunamadı" : "GameLoop kurulu";
            LaunchPathComboBox.SelectedItem = paths.FirstOrDefault(path =>
                string.Equals(
                    FileVersionInfo.GetVersionInfo(path).ProductVersion,
                    currentVersion,
                    StringComparison.OrdinalIgnoreCase)) ?? paths.FirstOrDefault();
        }
        catch (Exception exception)
        {
            ShowError("GameLoop sürümü okunamadı.", exception);
        }
    }

    private void UpdatePerformanceMetrics()
    {
        try
        {
            var snapshot = _performanceMonitor.Read();
            CpuUsageText.Text = snapshot.CpuPercent is double cpu
                ? $"{cpu:0}%"
                : "Ölçülüyor...";
            MemoryUsageText.Text =
                $"{FormatBytes(snapshot.MemoryUsedBytes)} / {FormatBytes(snapshot.MemoryTotalBytes)} ({snapshot.MemoryPercent:0}%)";
            _performanceHistoryStore.Append(new PerformanceHistoryPoint(
                DateTimeOffset.Now,
                snapshot.CpuPercent,
                (ulong)snapshot.MemoryUsedBytes,
                (ulong)snapshot.MemoryTotalBytes));
            RefreshPerformanceHistory();
            if (++_statusTicks >= 5)
            {
                _statusTicks = 0;
                GameLoopStatusText.Text = _inventoryScanner.IsGameLoopRunning()
                    ? "GameLoop çalışıyor"
                    : LaunchPathComboBox.Items.Count > 0 ? "GameLoop kurulu · boşta" : "GameLoop bulunamadı";
            }
        }
        catch (Exception exception)
        {
            _metricsTimer.Stop();
            CpuUsageText.Text = "Kullanılamıyor";
            MemoryUsageText.Text = "Kullanılamıyor";
            StatusText.Text = $"Sistem ölçümleri okunamadı: {exception.Message}";
        }
    }

    private void RefreshBackups()
    {
        try
        {
            BackupGrid.ItemsSource = _backupService.ListBackups();
        }
        catch (Exception exception)
        {
            ShowError("Yedek listesi okunamadı.", exception);
        }
    }

    private bool EnsureGameLoopStopped()
    {
        if (!_inventoryScanner.IsGameLoopRunning())
        {
            return true;
        }

        MessageBox.Show(
            "Ayar yedekleme ve geri yükleme öncesinde GameLoop'u tamamen kapat.",
            "GameLoop çalışıyor",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        return false;
    }

    private void SetBusy(bool isBusy, string? status = null)
    {
        _isBusy = isBusy;
        ScanButton.IsEnabled = !isBusy;
        BackupButton.IsEnabled = !isBusy;
        RestoreButton.IsEnabled = !isBusy;
        RefreshBackupsButton.IsEnabled = !isBusy;
        CleanTempButton.IsEnabled = !isBusy;
        UpdateButton.IsEnabled = !isBusy;
        LaunchGameButton.IsEnabled = !isBusy && !_recoveryBlocked;
        LaunchPubgButton.IsEnabled = !isBusy && !_recoveryBlocked;
        GameShortcutButton.IsEnabled = !isBusy && !_recoveryBlocked;
        BrowseShortcutButton.IsEnabled = !isBusy;
        RestoreSettingsButton.IsEnabled = !isBusy && (HasPendingSettings || _priorityMonitoring);
        StartPriorityButton.IsEnabled = !isBusy && !_recoveryBlocked && !_priorityMonitoring;
        HighPriorityCheckBox.IsEnabled = !isBusy && !_priorityMonitoring;
        ProcessorCountComboBox.IsEnabled = !isBusy && !_priorityMonitoring;
        PowerPlanComboBox.IsEnabled = !isBusy;
        GpuPreferenceComboBox.IsEnabled = !isBusy;
        LaunchPathComboBox.IsEnabled = !isBusy;
        EmulatorResolutionComboBox.IsEnabled = !isBusy;
        if (status is not null)
        {
            StatusText.Text = status;
        }
    }

    private static string FormatBytes(double bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var unit = 0;
        while (bytes >= 1024 && unit < units.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }

        return $"{bytes:0.##} {units[unit]}";
    }

    private void ShowError(string title, Exception exception)
    {
        StatusText.Text = $"{title} {exception.Message}";
        MessageBox.Show(
            $"{title}\n\n{exception.Message}",
            "GameLoop Performance",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }
}

internal sealed record ProcessorCountOption(string Name, int? Count);
