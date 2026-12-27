using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace GameLoopPerformance;

public sealed class GameLoopInventoryScanner
{
    private const string FirewallQuery =
        "Get-NetFirewallApplicationFilter -PolicyStore ActiveStore | " +
        "Where-Object { $_.Program -and ($_.Program -like '*\\Tencent\\GameLoop\\*' -or $_.Program -like '*\\Tencent\\GameLoopData\\*') } | " +
        "ForEach-Object { $_.Program } | Sort-Object -Unique";

    public IReadOnlyList<InventoryRow> Scan()
    {
        var rows = new List<InventoryRow>();
        AddFileSystemEntries(rows);
        AddGameLoopGraphicsLibraries(rows);
        AddRegistryEntries(rows);
        AddEmulatorResolutionEntries(rows);
        AddServiceEntry(rows);
        AddGpuPreferenceEntries(rows);
        AddGameModeEntry(rows);
        AddFirewallEntries(rows);
        rows.Add(new InventoryRow(
            "GameLoop grafik motoru",
            "OpenGL / Vulkan / Oto",
            "Doğrulanamadı",
            "GameLoop içindeki Geliştirici Modu ayarından seçilir; bu uygulama mevcut seçimi okuyamaz veya değiştiremez."));
        rows.AddRange(new GraphicsRuntimeService().ReadStatus());
        rows.AddRange(new WindowsSystemInventory().ReadStatus());
        return rows;
    }

    public string GetCurrentVersion()
    {
        return FindGameLoopExecutables()
            .Select(static executable => FileVersionInfo.GetVersionInfo(executable).ProductVersion)
            .Where(static version => !string.IsNullOrWhiteSpace(version))
            .OrderByDescending(static version => Version.TryParse(version, out var parsed) ? parsed : new Version())
            .FirstOrDefault() ?? "unknown";
    }

    public IReadOnlyList<string> GetGameLoopExecutables() =>
        FindGameLoopExecutables().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public IReadOnlyList<string> GetLaunchableExecutables() =>
        GetGameLoopExecutables()
            .Where(static path =>
                string.Equals(Path.GetFileName(path), "GameLoop.exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileName(path), "GameLoopLauncher.exe", StringComparison.OrdinalIgnoreCase))
            .OrderBy(GetLaunchPriority)
            .ThenByDescending(static path =>
                Version.TryParse(FileVersionInfo.GetVersionInfo(path).ProductVersion, out var version)
                    ? version
                    : new Version())
            .ToArray();

    public IReadOnlyList<string> GetPubgShortcuts()
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        var errors = new List<string>();
        var shortcuts = FindPubgShortcuts(roaming, desktop, programs, errors);
        if (errors.Count > 0)
        {
            throw new IOException($"Bazı PUBG kısayol konumları okunamadı: {string.Join("; ", errors)}");
        }

        return shortcuts.OrderBy(static path => path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public bool IsGameLoopRunning()
    {
        foreach (var name in new[]
                 {
                     "GameLoop", "GameLoopEmulator", "GameLoopVm", "GameLoopAssistant",
                     "GameLoopLauncher", "GameLoopDldSvr"
                 })
        {
            var processes = Process.GetProcessesByName(name);
            try
            {
                if (processes.Length > 0)
                {
                    return true;
                }
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }

        return false;
    }

    private static void AddFileSystemEntries(ICollection<InventoryRow> rows)
    {
        var programFilesRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        }.Where(static path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var commonPrograms = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
        var pinnedRoot = Path.Combine(
            roaming, "Microsoft", "Internet Explorer", "Quick Launch",
            "User Pinned", "ImplicitAppShortcuts");

        var paths = new List<(string Category, string Path)>();
        foreach (var programFiles in programFilesRoots)
        {
            paths.Add(("GameLoop klasörü", Path.Combine(programFiles, "Tencent", "GameLoop")));
            paths.Add(("GameLoop veri klasörü", Path.Combine(programFiles, "Tencent", "GameLoopData")));
        }

        paths.AddRange(
        [
            ("Kullanıcı verisi", Path.Combine(roaming, "Tencent", "GameLoop")),
            ("Kullanıcı verisi", Path.Combine(roaming, "Tencent", "Androws")),
            ("Geçici dosyalar", Path.Combine(local, "Temp", "Tencent", "GameLoop")),
            ("Geçici dosyalar", Path.Combine(local, "Temp", "Tencent", "Androws")),
            ("Geçici dosyalar", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", "Tencent", "GameLoop")),
            ("Geçici dosyalar", Path.Combine(local, "Temp", "AndroidEmulator")),
            ("Kısayol", Path.Combine(desktop, "GameLoop.lnk")),
            ("Kısayol", Path.Combine(commonPrograms, "GameLoop.lnk")),
            ("Paylaşılan Tencent telemetrisi (korunur)", Path.Combine(roaming, "Tencent", "beacon", "androws"))
        ]);

        var shortcutErrors = new List<string>();
        var pubgShortcuts = FindPubgShortcuts(roaming, desktop, Environment.GetFolderPath(Environment.SpecialFolder.Programs), shortcutErrors);
        paths.AddRange(pubgShortcuts.Select(static shortcut => ("PUBG oyun kısayolu", shortcut)));
        paths.AddRange(shortcutErrors.Select(static error =>
            ("PUBG kısayol araması", error)));
        if (Directory.Exists(pinnedRoot) &&
            !pubgShortcuts.Any(path => path.StartsWith(pinnedRoot, StringComparison.OrdinalIgnoreCase)))
        {
            paths.Add(("PUBG oyun kısayolu", Path.Combine(pinnedRoot, "PUBG MOBILE.lnk")));
        }

        foreach (var (category, path) in paths)
        {
            var exists = Directory.Exists(path) || File.Exists(path);
            rows.Add(new InventoryRow(category, path, exists ? "Bulundu" : "Bulunamadı", ""));
        }
    }

    private static IReadOnlyList<string> FindPubgShortcuts(
        string roaming, string desktop, string programs, ICollection<string> errors)
    {
        var pinnedRoot = Path.Combine(
            roaming, "Microsoft", "Internet Explorer", "Quick Launch",
            "User Pinned", "ImplicitAppShortcuts");
        var candidates = new List<string>();
        AddMatchingShortcut(desktop, candidates, errors);
        AddMatchingShortcut(programs, candidates, errors);
        AddMatchingShortcut(pinnedRoot, candidates, errors, recursive: true);
        return candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void AddMatchingShortcut(
        string root, ICollection<string> paths, ICollection<string> errors, bool recursive = false)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        try
        {
            var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            foreach (var path in Directory.EnumerateFiles(root, "*.lnk", option))
            {
                if (Path.GetFileNameWithoutExtension(path).Contains("PUBG", StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(path))
                {
                    paths.Add(Path.GetFullPath(path));
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            errors.Add($"{root}: {exception.Message}");
        }
    }

    private static void AddRegistryEntries(ICollection<InventoryRow> rows)
    {
        var keys = new (string Name, RegistryHive Hive, RegistryView View, string SubKey)[]
        {
            ("HKLM\\SOFTWARE\\Tencent\\GameLoop", RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Tencent\GameLoop"),
            ("HKLM\\SOFTWARE\\Classes\\GameLoop", RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Classes\GameLoop"),
            ("HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\com.tencent.ig", RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\com.tencent.ig"),
            ("HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\GameLoop", RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\GameLoop"),
            ("HKLM\\SOFTWARE\\Tencent\\GameLoop (32-bit)", RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Tencent\GameLoop"),
            ("HKCU\\SOFTWARE\\Tencent\\GameLoop", RegistryHive.CurrentUser, RegistryView.Default, @"SOFTWARE\Tencent\GameLoop"),
            ("HKCU\\SOFTWARE\\Tencent\\Androws", RegistryHive.CurrentUser, RegistryView.Default, @"SOFTWARE\Tencent\Androws")
        };

        foreach (var (name, hive, view, subKey) in keys)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var key = baseKey.OpenSubKey(subKey, writable: false);
                rows.Add(new InventoryRow("Kayıt defteri", name, key is null ? "Bulunamadı" : "Bulundu", ""));
            }

            catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException)
            {
                rows.Add(new InventoryRow("Kayıt defteri", name, "Erişim hatası", exception.Message));
            }
        }
    }

    private static void AddGameLoopGraphicsLibraries(ICollection<InventoryRow> rows)
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        }
        .Where(static path => !string.IsNullOrWhiteSpace(path))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .SelectMany(static root => new[]
        {
            Path.Combine(root, "Tencent", "GameLoop", "Application"),
            Path.Combine(root, "Tencent", "GameLoopData", "Component", "GameLoop")
        });

        foreach (var root in roots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                foreach (var directory in new[] { root }.Concat(Directory.EnumerateDirectories(root)))
                {
                    foreach (var library in new[] { "opengl32.dll", "vulkan-1.dll" })
                    {
                        var path = Path.Combine(directory, library);
                        if (File.Exists(path))
                        {
                            rows.Add(new InventoryRow(
                                "GameLoop grafik kitaplığı", path, "Bulundu",
                                "Dosyanın bulunması seçili renderer veya aktif kullanımı kanıtlamaz."));
                        }
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                rows.Add(new InventoryRow("GameLoop grafik kitaplığı", root, "Denetlenemedi", exception.Message));
            }
        }
    }

    private static void AddEmulatorResolutionEntries(ICollection<InventoryRow> rows)
    {
        const string keyPath = @"Software\Tencent\MobileGamePC";
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: false);
            foreach (var name in new[] { "VMResWidth", "VMResHeight", "VMDPI" })
            {
                var value = key?.GetValue(name);
                rows.Add(new InventoryRow(
                    "GameLoop görüntü ayarı",
                    $@"HKCU\{keyPath}\{name}",
                    value is null ? "Ayarlanmamış" : "Bulundu",
                    value?.ToString() ?? "GameLoop varsayılanı kullanılıyor."));
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            rows.Add(new InventoryRow("GameLoop görüntü ayarı", keyPath, "Denetlenemedi", exception.Message));
        }
    }

    private static void AddServiceEntry(ICollection<InventoryRow> rows)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "sc.exe",
                ArgumentList = { "query", "GameLoopService" },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });

            if (process is null)
            {
                rows.Add(new InventoryRow("Hizmet", "GameLoopService", "Denetlenemedi", "sc.exe başlatılamadı."));
                return;
            }

            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                process.Kill(entireProcessTree: true);
                rows.Add(new InventoryRow("Hizmet", "GameLoopService", "Zaman aşımı", "Hizmet sorgusu 5 saniyede tamamlanmadı."));
                return;
            }

            var output = outputTask.GetAwaiter().GetResult().Trim();
            var error = errorTask.GetAwaiter().GetResult().Trim();
            var details = $"{output}\n{error}".Trim();
            var status = process.ExitCode == 0
                ? "Bulundu"
                : details.Contains("1060", StringComparison.Ordinal)
                    ? "Bulunamadı"
                    : "Denetlenemedi";
            rows.Add(new InventoryRow("Hizmet", "GameLoopService", status, details));
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            rows.Add(new InventoryRow("Hizmet", "GameLoopService", "Denetlenemedi", exception.Message));
        }
    }

    private static void AddGpuPreferenceEntries(ICollection<InventoryRow> rows)
    {
        const string keyPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: false);
            var actualExecutables = FindGameLoopExecutables().ToArray();
            var knownPaths = new HashSet<string>(actualExecutables, StringComparer.OrdinalIgnoreCase);
            var highPerformanceCount = 0;
            foreach (var executable in actualExecutables)
            {
                var preference = key?.GetValue(executable)?.ToString();
                if (preference?.Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .Any(static value => string.Equals(value.Trim(), "GpuPreference=2", StringComparison.OrdinalIgnoreCase)) == true)
                {
                    highPerformanceCount++;
                }

                rows.Add(new InventoryRow(
                    "Windows GPU tercihi",
                    executable,
                    preference is null ? "Ayarlanmamış" : "Bulundu",
                    preference ?? "Windows varsayılan GPU tercihi kullanılıyor."));
            }

            if (actualExecutables.Length > 0)
            {
                rows.Add(new InventoryRow(
                    "Windows GPU özeti",
                    "Yüksek performans tercihi",
                    $"{highPerformanceCount}/{actualExecutables.Length}",
                    "Bu kayıt tercihi gösterir; oyunun hangi GPU'yu kullandığını doğrulamaz."));
            }

            var staleEntries = key?.GetValueNames()
                .Where(static name =>
                    name.Contains(@"\Tencent\GameLoop\", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains(@"\Tencent\GameLoopData\", StringComparison.OrdinalIgnoreCase))
                .Where(name => !knownPaths.Contains(name))
                .ToArray() ?? [];
            foreach (var executable in staleEntries)
            {
                rows.Add(new InventoryRow(
                    "Windows GPU tercihi",
                    executable,
                    "Dosya bulunamadı",
                    key!.GetValue(executable)?.ToString() ?? ""));
            }

            if (actualExecutables.Length == 0 && staleEntries.Length == 0)
            {
                rows.Add(new InventoryRow("Windows GPU tercihi", keyPath, "GameLoop çalıştırılabilir dosyası bulunamadı", ""));
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            rows.Add(new InventoryRow("Windows GPU tercihi", keyPath, "Erişim hatası", exception.Message));
        }
    }

    private static void AddFirewallEntries(ICollection<InventoryRow> rows)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", FirewallQuery },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });

            if (process is null)
            {
                rows.Add(new InventoryRow("Güvenlik duvarı", "GameLoop uygulama kuralları", "Denetlenemedi", "PowerShell başlatılamadı."));
                return;
            }

            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(10000))
            {
                process.Kill(entireProcessTree: true);
                rows.Add(new InventoryRow("Güvenlik duvarı", "GameLoop uygulama kuralları", "Zaman aşımı", "Sorgu 10 saniyede tamamlanmadı."));
                return;
            }

            var output = outputTask.GetAwaiter().GetResult().Trim();
            var error = errorTask.GetAwaiter().GetResult().Trim();
            if (process.ExitCode != 0)
            {
                rows.Add(new InventoryRow("Güvenlik duvarı", "GameLoop uygulama kuralları", "Denetlenemedi", error));
                return;
            }

            var programs = output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (programs.Length == 0)
            {
                rows.Add(new InventoryRow("Güvenlik duvarı", "GameLoop uygulama kuralları", "Bulunamadı", ""));
                return;
            }

            foreach (var program in programs)
            {
                rows.Add(new InventoryRow("Güvenlik duvarı", program, "Bulundu", ""));
            }
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            rows.Add(new InventoryRow("Güvenlik duvarı", "GameLoop uygulama kuralları", "Denetlenemedi", exception.Message));
        }
    }

    private static void AddGameModeEntry(ICollection<InventoryRow> rows)
    {
        const string keyPath = @"Software\Microsoft\GameBar";
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: false);
            foreach (var valueName in new[] { "AutoGameModeEnabled", "AllowAutoGameMode" })
            {
                var value = key?.GetValue(valueName);
                rows.Add(new InventoryRow(
                    "Windows Oyun Modu",
                    $@"HKCU\{keyPath}\{valueName}",
                    value is null ? "Varsayılan" : "Bulundu",
                    value?.ToString() ?? "Değer ayarlanmamış."));
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            rows.Add(new InventoryRow("Windows Oyun Modu", keyPath, "Erişim hatası", exception.Message));
        }
    }

    private static IEnumerable<string> FindGameLoopExecutables()
    {
        var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            }
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(static programFiles => new[]
            {
                Path.Combine(programFiles, "Tencent", "GameLoop", "Application"),
                Path.Combine(programFiles, "Tencent", "GameLoopData", "Component", "GameLoop")
            });
        var executableNames = new[]
        {
            "GameLoop.exe",
            "GameLoopEmulator.exe",
            "GameLoopVm.exe",
            "GameLoopAssistant.exe",
            "GameLoopAssistantToast.exe",
            "GameLoopLauncher.exe",
            "GameLoopDldSvr.exe",
            "GameLoopXyAcc.exe",
            "CefRendererProcess.exe"
        };
        var nestedExecutablePaths = new[]
        {
            Path.Combine("GameLoopBox", "GLABoxHeadless.exe"),
            Path.Combine("leigod", "leishenSdk_yyb.exe")
        };

        foreach (var root in roots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var executableName in executableNames)
            {
                var directPath = Path.Combine(root, executableName);
                if (File.Exists(directPath))
                {
                    yield return directPath;
                }
            }

            foreach (var relativePath in nestedExecutablePaths)
            {
                var nestedPath = Path.Combine(root, relativePath);
                if (File.Exists(nestedPath))
                {
                    yield return nestedPath;
                }
            }

            foreach (var versionDirectory in Directory.EnumerateDirectories(root))
            {
                foreach (var executableName in executableNames)
                {
                    var versionedPath = Path.Combine(versionDirectory, executableName);
                    if (File.Exists(versionedPath))
                    {
                        yield return versionedPath;
                    }
                }

                foreach (var relativePath in nestedExecutablePaths)
                {
                    var nestedPath = Path.Combine(versionDirectory, relativePath);
                    if (File.Exists(nestedPath))
                    {
                        yield return nestedPath;
                    }
                }
            }
        }
    }

    private static int GetLaunchPriority(string path)
    {
        var isApplicationPath = path.Contains(
            @"\Tencent\GameLoop\Application\",
            StringComparison.OrdinalIgnoreCase);
        var executableName = Path.GetFileName(path);
        if (isApplicationPath && string.Equals(executableName, "GameLoop.exe", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (isApplicationPath && string.Equals(executableName, "GameLoopLauncher.exe", StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        return string.Equals(executableName, "GameLoop.exe", StringComparison.OrdinalIgnoreCase) ? 2 : 3;
    }
}
