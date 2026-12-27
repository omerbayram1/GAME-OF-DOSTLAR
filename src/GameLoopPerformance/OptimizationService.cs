using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GameLoopPerformance;

public sealed class OptimizationService
{
    private const string GpuPreferencesKey = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private const string GameBarKey = @"Software\Microsoft\GameBar";
    private const string MobileGamePcKey = @"Software\Tencent\MobileGamePC";
    private readonly NvidiaProfileService _nvidiaProfileService = new();
    private static readonly Guid HighPerformancePlanId = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly HashSet<string> GameLoopExecutableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "GameLoop.exe",
        "GameLoopEmulator.exe",
        "GameLoopVm.exe",
        "GameLoopAssistant.exe",
        "GameLoopAssistantToast.exe",
        "GameLoopLauncher.exe",
        "GLABoxHeadless.exe",
        "CefRendererProcess.exe",
        "GameLoopDldSvr.exe",
        "GameLoopXyAcc.exe",
        "leishenSdk_yyb.exe"
    };
    private static readonly Regex PowerSchemeRegex = new(
        @"(?<id>[0-9a-fA-F-]{36}).*?\((?<name>[^)]*)\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ActiveSchemeRegex = new(
        @"(?<id>[0-9a-fA-F-]{36})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _statePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GameLoopPerformance",
        "optimization-state.json");

    public bool HasPendingChanges => File.Exists(_statePath);

    public (int Width, int Height, int Dpi)? GetEmulatorResolution()
    {
        using var key = Registry.CurrentUser.OpenSubKey(MobileGamePcKey, writable: false);
        if (key is null)
        {
            return null;
        }

        var width = ReadDword(key, "VMResWidth");
        var height = ReadDword(key, "VMResHeight");
        var dpi = ReadDword(key, "VMDPI");
        return width is > 0 && height is > 0 && dpi is > 0
            ? (width.Value, height.Value, dpi.Value)
            : null;
    }

    public void ApplyEmulatorResolution(int width, int height, int dpi)
    {
        if (width is < 640 or > 7680 || height is < 480 or > 4320 || dpi is < 100 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "GameLoop çözünürlüğü veya DPI desteklenen aralığın dışında.");
        }

        using var existingKey = Registry.CurrentUser.OpenSubKey(MobileGamePcKey, writable: false);
        var state = ReadState();
        state.MobileGamePcKeyExisted ??= existingKey is not null;
        foreach (var (name, _) in new[] { ("VMResWidth", width), ("VMResHeight", height), ("VMDPI", dpi) })
        {
            if (state.MobileGamePcValues.Any(
                    entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var existed = existingKey?.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase) == true;
            var value = existed ? ReadDword(existingKey!, name) : null;
            if (existed && value is null)
            {
                throw new InvalidDataException($"GameLoop kayıt değeri DWORD türünde değil: {name}");
            }

            state.MobileGamePcValues.Add(new RegistryDwordSnapshot(name, existed, value));
        }

        SaveState(state);
        using var key = Registry.CurrentUser.CreateSubKey(MobileGamePcKey, writable: true)
            ?? throw new InvalidOperationException("GameLoop MobileGamePC kayıt defteri anahtarı oluşturulamadı.");
        key.SetValue("VMResWidth", width, RegistryValueKind.DWord);
        key.SetValue("VMResHeight", height, RegistryValueKind.DWord);
        key.SetValue("VMDPI", dpi, RegistryValueKind.DWord);
    }

    public async Task<IReadOnlyList<PowerPlan>> GetPowerPlansAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunPowerCfgAsync(["/list"], cancellationToken);
        EnsureSuccess(result, "Windows güç planları okunamadı.");

        var plans = new List<PowerPlan>();
        foreach (Match match in PowerSchemeRegex.Matches(result.StandardOutput))
        {
            if (Guid.TryParse(match.Groups["id"].Value, out var id))
            {
                plans.Add(new PowerPlan(id, match.Groups["name"].Value.Trim()));
            }
        }

        if (plans.Count == 0)
        {
            throw new InvalidDataException("powercfg çıktısında kullanılabilir güç planı bulunamadı.");
        }

        return plans;
    }

    public async Task<PowerPlan?> GetHighPerformancePlanAsync(CancellationToken cancellationToken = default)
    {
        var plans = await GetPowerPlansAsync(cancellationToken);
        return plans.FirstOrDefault(plan =>
            plan.Id == HighPerformancePlanId ||
            plan.Name.Contains("yüksek performans", StringComparison.OrdinalIgnoreCase) ||
            plan.Name.Contains("high performance", StringComparison.OrdinalIgnoreCase));
    }

    public async Task ApplyPowerPlanAsync(Guid planId, CancellationToken cancellationToken = default)
    {
        var plans = await GetPowerPlansAsync(cancellationToken);
        if (!plans.Any(plan => plan.Id == planId))
        {
            throw new InvalidOperationException("Seçilen güç planı artık Windows'ta bulunmuyor.");
        }

        var currentPlan = await GetActivePowerPlanIdAsync(cancellationToken);
        if (currentPlan == planId)
        {
            return;
        }

        var state = ReadState();
        state.OriginalPowerPlanId ??= currentPlan;
        SaveState(state);

        var result = await RunPowerCfgAsync(["/setactive", planId.ToString("D")], cancellationToken);
        EnsureSuccess(result, "Güç planı değiştirilemedi. Yönetici izni gerekebilir.");
    }

    public void ApplyGpuPreference(IEnumerable<string> gameLoopExecutables, int preference)
    {
        ArgumentNullException.ThrowIfNull(gameLoopExecutables);
        if (preference is < 0 or > 2)
        {
            throw new ArgumentOutOfRangeException(nameof(preference), "Windows GPU preference must be 0, 1, or 2.");
        }

        var executables = gameLoopExecutables
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (executables.Length == 0)
        {
            throw new InvalidOperationException("GPU tercihi ayarlanacak GameLoop çalıştırılabilir dosyası bulunamadı.");
        }

        foreach (var executable in executables)
        {
            if (!File.Exists(executable) ||
                !GameLoopExecutableNames.Contains(Path.GetFileName(executable)) ||
                !IsGameLoopInstallPath(executable))
            {
                throw new UnauthorizedAccessException($"Bu dosya GameLoop GPU tercihi kapsamına alınamaz: {executable}");
            }
        }

        using var existingKey = Registry.CurrentUser.OpenSubKey(GpuPreferencesKey, writable: false);
        var state = ReadState();
        state.GpuPreferenceKeyExisted ??= existingKey is not null;

        foreach (var executable in executables)
        {
            if (state.GpuPreferences.Any(
                    entry => string.Equals(entry.Path, executable, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            string? value = null;
            var existed = existingKey?.GetValueNames().Contains(executable, StringComparer.OrdinalIgnoreCase) == true;
            if (existed)
            {
                if (existingKey!.GetValueKind(executable) != RegistryValueKind.String)
                {
                    throw new InvalidDataException($"GPU tercihi kayıt defteri değeri beklenmeyen türde: {executable}");
                }

                value = existingKey.GetValue(executable)?.ToString();
            }

            state.GpuPreferences.Add(new GpuPreferenceSnapshot(executable, existed, value));
        }

        SaveState(state);
        using var key = Registry.CurrentUser.CreateSubKey(GpuPreferencesKey, writable: true)
            ?? throw new InvalidOperationException("Windows GPU tercih kayıt defteri anahtarı oluşturulamadı.");
        foreach (var executable in executables)
        {
            key.SetValue(executable, $"GpuPreference={preference};", RegistryValueKind.String);
        }
    }

    public void ApplyWindowsGameMode()
    {
        using var existingKey = Registry.CurrentUser.OpenSubKey(GameBarKey, writable: false);
        var state = ReadState();
        state.GameBarKeyExisted ??= existingKey is not null;

        foreach (var valueName in new[] { "AutoGameModeEnabled", "AllowAutoGameMode" })
        {
            if (state.GameModeValues.Any(
                    entry => string.Equals(entry.Name, valueName, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var existed = existingKey?.GetValueNames().Contains(valueName, StringComparer.OrdinalIgnoreCase) == true;
            int? value = null;
            if (existed)
            {
                if (existingKey!.GetValueKind(valueName) != RegistryValueKind.DWord)
                {
                    throw new InvalidDataException($"Windows Oyun Modu değeri beklenmeyen türde: {valueName}");
                }

                value = Convert.ToInt32(existingKey.GetValue(valueName), System.Globalization.CultureInfo.InvariantCulture);
            }

            state.GameModeValues.Add(new RegistryDwordSnapshot(valueName, existed, value));
        }

        SaveState(state);
        using var key = Registry.CurrentUser.CreateSubKey(GameBarKey, writable: true)
            ?? throw new InvalidOperationException("Windows Oyun Modu kayıt defteri anahtarı oluşturulamadı.");
        key.SetValue("AutoGameModeEnabled", 1, RegistryValueKind.DWord);
        key.SetValue("AllowAutoGameMode", 1, RegistryValueKind.DWord);
    }

    public IReadOnlyList<NvidiaProfileSnapshot> ApplyNvidiaProfileSettings(
        IEnumerable<string> gameLoopExecutables,
        uint textureQuality,
        uint verticalSync)
    {
        ArgumentNullException.ThrowIfNull(gameLoopExecutables);
        var state = ReadState();
        if (state.NvidiaProfileSnapshots.Count > 0)
        {
            _nvidiaProfileService.Apply(gameLoopExecutables, textureQuality, verticalSync);
            return state.NvidiaProfileSnapshots;
        }

        return _nvidiaProfileService.CaptureAndApply(gameLoopExecutables, textureQuality, verticalSync, snapshots =>
        {
            state.NvidiaProfileSnapshots = snapshots.ToList();
            SaveState(state);
        });
    }

    public async Task RestorePreviousSettingsAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_statePath))
        {
            throw new InvalidOperationException("Geri alınacak performans ayarı bulunamadı.");
        }

        var state = ReadState();
        var errors = new List<Exception>();
        if (state.NvidiaProfileSnapshots.Count > 0)
        {
            try
            {
                _nvidiaProfileService.Restore(state.NvidiaProfileSnapshots);
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }
        }

        if (state.OriginalPowerPlanId is Guid planId)
        {
            try
            {
                var result = await RunPowerCfgAsync(["/setactive", planId.ToString("D")], cancellationToken);
                EnsureSuccess(result, "Önceki güç planı geri yüklenemedi.");
            }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or TimeoutException)
            {
                errors.Add(exception);
            }
        }

        if (state.GpuPreferences.Count > 0)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(GpuPreferencesKey, writable: true);
                if (key is null)
                {
                    if (state.GpuPreferences.Any(static entry => entry.Existed))
                    {
                        throw new InvalidOperationException("Önceki GPU tercih kayıt defteri anahtarı bulunamadı.");
                    }
                }
                else
                {
                    foreach (var entry in state.GpuPreferences)
                    {
                        if (entry.Existed)
                        {
                            key.SetValue(entry.Path, entry.Value ?? "", RegistryValueKind.String);
                        }
                        else
                        {
                            key.DeleteValue(entry.Path, throwOnMissingValue: false);
                        }
                    }
                }
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
            {
                errors.Add(exception);
            }
        }

        if (state.GameModeValues.Count > 0)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(GameBarKey, writable: true);
                if (key is null)
                {
                    if (state.GameModeValues.Any(static entry => entry.Existed))
                    {
                        throw new InvalidOperationException("Önceki Windows Oyun Modu kayıt defteri anahtarı bulunamadı.");
                    }
                }
                else
                {
                    foreach (var entry in state.GameModeValues)
                    {
                        if (entry.Existed)
                        {
                            key.SetValue(entry.Name, entry.Value ?? 0, RegistryValueKind.DWord);
                        }
                        else
                        {
                            key.DeleteValue(entry.Name, throwOnMissingValue: false);
                        }
                    }
                }
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
            {
                errors.Add(exception);
            }
        }

        if (state.MobileGamePcValues.Count > 0)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(MobileGamePcKey, writable: true);
                if (key is null)
                {
                    if (state.MobileGamePcValues.Any(static entry => entry.Existed))
                    {
                        throw new InvalidOperationException("Önceki GameLoop görüntü ayarı kayıt anahtarı bulunamadı.");
                    }
                }
                else
                {
                    foreach (var entry in state.MobileGamePcValues)
                    {
                        if (entry.Existed)
                        {
                            key.SetValue(entry.Name, entry.Value!.Value, RegistryValueKind.DWord);
                        }
                        else
                        {
                            key.DeleteValue(entry.Name, throwOnMissingValue: false);
                        }
                    }
                }
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
            {
                errors.Add(exception);
            }
        }

        if (errors.Count > 0)
        {
            throw new AggregateException("Bazı ayarlar geri alınamadı. Uygulamayı yönetici olarak çalıştırıp tekrar deneyin.", errors);
        }

        DeleteEmptyKeyIfCreated(GpuPreferencesKey, state.GpuPreferenceKeyExisted);
        DeleteEmptyKeyIfCreated(GameBarKey, state.GameBarKeyExisted);
        DeleteEmptyKeyIfCreated(MobileGamePcKey, state.MobileGamePcKeyExisted);

        File.Delete(_statePath);
    }

    public async Task<Guid> GetActivePowerPlanIdAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunPowerCfgAsync(["/getactivescheme"], cancellationToken);
        EnsureSuccess(result, "Etkin Windows güç planı okunamadı.");
        var match = ActiveSchemeRegex.Match(result.StandardOutput);
        if (!match.Success || !Guid.TryParse(match.Groups["id"].Value, out var id))
        {
            throw new InvalidDataException("powercfg çıktısından etkin güç planı çözümlenemedi.");
        }

        return id;
    }

    private OptimizationState ReadState()
    {
        if (!File.Exists(_statePath))
        {
            return new OptimizationState();
        }

        using var stream = File.OpenRead(_statePath);
        return JsonSerializer.Deserialize<OptimizationState>(stream, JsonOptions)
            ?? throw new InvalidDataException("Önceki ayarların yedek dosyası bozuk.");
    }

    private static int? ReadDword(RegistryKey key, string name)
    {
        if (!key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        if (key.GetValueKind(name) != RegistryValueKind.DWord)
        {
            throw new InvalidDataException($"GameLoop kayıt değeri DWORD türünde değil: {name}");
        }

        return Convert.ToInt32(key.GetValue(name), System.Globalization.CultureInfo.InvariantCulture);
    }

    private void SaveState(OptimizationState state)
    {
        var directory = Path.GetDirectoryName(_statePath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = $"{_statePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = File.Create(temporaryPath))
            {
                JsonSerializer.Serialize(stream, state, JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, _statePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static void DeleteEmptyKeyIfCreated(string keyPath, bool? originallyExisted)
    {
        if (originallyExisted is not false)
        {
            return;
        }

        bool isEmpty;
        using (var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: false))
        {
            isEmpty = key is { ValueCount: 0, SubKeyCount: 0 };
        }

        if (isEmpty)
        {
            Registry.CurrentUser.DeleteSubKey(keyPath, throwOnMissingSubKey: false);
        }
    }

    private static bool IsGameLoopInstallPath(string path)
    {
        var normalized = path.Replace('/', '\\');
        return normalized.Contains(@"\Tencent\GameLoop\", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains(@"\Tencent\GameLoopData\", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<ProcessResult> RunPowerCfgAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var systemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var executable = Path.Combine(systemDirectory, "powercfg.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = File.Exists(executable) ? executable : "powercfg.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("powercfg.exe başlatılamadı.");
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var linkedToken = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await process.WaitForExitAsync(linkedToken.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException("powercfg.exe 10 saniyede tamamlanmadı.");
        }

        return new ProcessResult(
            process.ExitCode,
            await outputTask,
            await errorTask);
    }

    private static void EnsureSuccess(ProcessResult result, string message)
    {
        if (result.ExitCode != 0)
        {
            var details = string.Join(Environment.NewLine, new[] { result.StandardOutput, result.StandardError }
                .Where(static output => !string.IsNullOrWhiteSpace(output)));
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(details) ? message : $"{message}\n{details}");
        }
    }

    private sealed class OptimizationState
    {
        public OptimizationState()
        {
        }

        public Guid? OriginalPowerPlanId { get; set; }
        public bool? GpuPreferenceKeyExisted { get; set; }
        public bool? GameBarKeyExisted { get; set; }
        public bool? MobileGamePcKeyExisted { get; set; }
        public List<GpuPreferenceSnapshot> GpuPreferences { get; set; } = [];
        public List<RegistryDwordSnapshot> GameModeValues { get; set; } = [];
        public List<RegistryDwordSnapshot> MobileGamePcValues { get; set; } = [];
        public List<NvidiaProfileSnapshot> NvidiaProfileSnapshots { get; set; } = [];
    }

    private sealed record GpuPreferenceSnapshot(string Path, bool Existed, string? Value);
    private sealed record RegistryDwordSnapshot(string Name, bool Existed, int? Value);

    private sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);
}
