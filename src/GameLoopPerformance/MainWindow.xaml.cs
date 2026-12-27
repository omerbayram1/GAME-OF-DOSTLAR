using System.Diagnostics;
using System.IO;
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
    private readonly DispatcherTimer _metricsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _allowClose;
    private bool _closeRestoreInProgress;
    private bool _recoveryBlocked;
    private bool _isBusy;
    private int _statusTicks;

    public MainWindow()
    {
        InitializeComponent();
        GpuPreferenceComboBox.ItemsSource = GpuPreferenceOption.Available;
        GpuPreferenceComboBox.SelectedItem =
            GpuPreferenceOption.Available.First(static option => option.Value == 2);
        RefreshBackups();
        RestoreSettingsButton.IsEnabled = _optimizationService.HasPendingChanges;
        _metricsTimer.Tick += (_, _) => UpdatePerformanceMetrics();
        Loaded += async (_, _) => await InitializeAsync();
        Closed += (_, _) => _metricsTimer.Stop();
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
        if (_optimizationService.HasPendingChanges)
        {
            try
            {
                await _optimizationService.RestorePreviousSettingsAsync();
                RestoreSettingsButton.IsEnabled = false;
                StatusText.Text = "Önceki uygulama oturumundan kalan ayarlar geri yüklendi.";
            }
            catch (Exception exception)
            {
                _recoveryBlocked = _optimizationService.HasPendingChanges;
                ShowError("Önceki oturumun ayarları geri yüklenemedi.", exception);
            }
        }

        await LoadPowerPlansAsync();
        LoadLaunchPaths();
        SetBusy(false);
        await ScanAsync();
        UpdatePerformanceMetrics();
        _metricsTimer.Start();
        await CheckForUpdatesAsync(showUpToDate: false);
    }

    private async void LaunchGameButton_Click(object sender, RoutedEventArgs e)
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

        if (PowerPlanComboBox.SelectedItem is not PowerPlan plan ||
            GpuPreferenceComboBox.SelectedItem is not GpuPreferenceOption gpuPreference ||
            LaunchPathComboBox.SelectedItem is not string launchPath)
        {
            MessageBox.Show(
                "Başlatmadan önce Windows güç planı ve GameLoop çalıştırılabilir dosyasını seç.",
                "GameLoop Performance",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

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

        if (MessageBox.Show(
                $"\"{plan.Name}\" güç planı, Windows Oyun Modu ve \"{gpuPreference.Name}\" GPU tercihi {executables.Count} GameLoop .exe dosyası için uygulanıp GameLoop başlatılacak. Uygulamayı kapatınca önceki ayarlar geri yüklenecek.\n\nDevam edilsin mi?",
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

            Process? process;
            try
            {
                process = Process.Start(new ProcessStartInfo
                {
                    FileName = launchPath,
                    WorkingDirectory = Path.GetDirectoryName(launchPath)!,
                    UseShellExecute = true
                });
            }
            catch (System.ComponentModel.Win32Exception exception) when (exception.NativeErrorCode == 1223)
            {
                throw new InvalidOperationException(
                    "GameLoop için Windows yönetici izni onaylanmadı; ayarlar geri alınacak.", exception);
            }
            if (process is null)
            {
                throw new InvalidOperationException("GameLoop başlatılamadı.");
            }

            process.Dispose();
            RestoreSettingsButton.IsEnabled = _optimizationService.HasPendingChanges;
            CurrentPowerPlanText.Text = $"Etkin güç planı: {plan.Name}";
            StatusText.Text = "GameLoop seçilen ayarlarla başlatıldı. PUBG Mobile Beta'yı emulator içinden aç; bu pencere kapanınca önceki Windows ayarları geri yüklenir.";
            GameLoopStatusText.Text = "GameLoop başlatıldı";
        }
        catch (Exception exception)
        {
            var message = exception;
            if (_optimizationService.HasPendingChanges)
            {
                try
                {
                    await _optimizationService.RestorePreviousSettingsAsync();
                    _recoveryBlocked = false;
                    RestoreSettingsButton.IsEnabled = false;
                    await LoadPowerPlansAsync();
                }
                catch (Exception restoreException)
                {
                    message = new AggregateException(exception, restoreException);
                    _recoveryBlocked = _optimizationService.HasPendingChanges;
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

    private async void RestoreSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_optimizationService.HasPendingChanges)
        {
            RestoreSettingsButton.IsEnabled = false;
            StatusText.Text = "Geri alınacak değişiklik yok.";
            return;
        }

        if (MessageBox.Show(
                "Önceki güç planı, Windows Oyun Modu ve GPU tercihleri geri yüklenecek. Devam edilsin mi?",
                "Değişiklikleri geri al",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            SetBusy(true, "Önceki sistem ayarları geri yükleniyor...");
            await _optimizationService.RestorePreviousSettingsAsync();
            RestoreSettingsButton.IsEnabled = false;
            await LoadPowerPlansAsync();
            InventoryGrid.ItemsSource = await Task.Run(_inventoryScanner.Scan);
            _recoveryBlocked = false;
            StatusText.Text = "Önceki güç planı, Windows Oyun Modu ve GPU tercihleri geri yüklendi.";
        }
        catch (Exception exception)
        {
            _recoveryBlocked = _optimizationService.HasPendingChanges;
            ShowError("Bazı ayarlar geri yüklenemedi.", exception);
            RestoreSettingsButton.IsEnabled = _optimizationService.HasPendingChanges;
        }
        finally
        {
            SetBusy(false);
        }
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

        if (!_optimizationService.HasPendingChanges)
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
            await _optimizationService.RestorePreviousSettingsAsync();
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
        RestoreSettingsButton.IsEnabled = !isBusy && _optimizationService.HasPendingChanges;
        PowerPlanComboBox.IsEnabled = !isBusy;
        GpuPreferenceComboBox.IsEnabled = !isBusy;
        LaunchPathComboBox.IsEnabled = !isBusy;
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
