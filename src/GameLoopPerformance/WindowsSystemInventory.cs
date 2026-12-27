using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace GameLoopPerformance;

public sealed class WindowsSystemInventory
{
    private const string Query = """
        $ErrorActionPreference = 'Stop'
        [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
        $rows = [System.Collections.Generic.List[object]]::new()
        function AddRow($category, $item, $status, $details) {
            $rows.Add([pscustomobject]@{ Category=$category; Item=$item; Status=$status; Details=$details })
        }
        try {
            $cpu = @(Get-CimInstance -ClassName Win32_Processor -ErrorAction Stop)
            if ($cpu.Count -eq 0 -or @($cpu | Where-Object { $null -eq $_.VirtualizationFirmwareEnabled }).Count -gt 0) {
                AddRow 'Sanallaştırma' 'CPU firmware sanallaştırması' 'Bilinmiyor' 'Windows durumu bildirmedi.'
            } elseif (@($cpu | Where-Object { -not $_.VirtualizationFirmwareEnabled }).Count -eq 0) {
                AddRow 'Sanallaştırma' 'CPU firmware sanallaştırması' 'Açık' 'Win32_Processor raporu.'
            } else {
                AddRow 'Sanallaştırma' 'CPU firmware sanallaştırması' 'Kapalı veya kısmi' 'Win32_Processor raporu; BIOS/UEFI ayarını kontrol edin.'
            }
        } catch { AddRow 'Sanallaştırma' 'CPU firmware sanallaştırması' 'Denetlenemedi' $_.Exception.Message }
        try {
            $computer = Get-CimInstance -ClassName Win32_ComputerSystem -ErrorAction Stop
            if ($null -eq $computer.HypervisorPresent) {
                AddRow 'Sanallaştırma' 'Windows hiper yöneticisi' 'Bilinmiyor' 'Windows durumu bildirmedi.'
            } elseif ($computer.HypervisorPresent) {
                AddRow 'Sanallaştırma' 'Windows hiper yöneticisi' 'Çalışıyor' 'Win32_ComputerSystem raporu.'
            } else {
                AddRow 'Sanallaştırma' 'Windows hiper yöneticisi' 'Çalışmıyor' 'Win32_ComputerSystem raporu.'
            }
        } catch { AddRow 'Sanallaştırma' 'Windows hiper yöneticisi' 'Denetlenemedi' $_.Exception.Message }
        foreach ($feature in @('Microsoft-Hyper-V-All','VirtualMachinePlatform','HypervisorPlatform','Containers-DisposableClientVM')) {
            try {
                $info = Get-WindowsOptionalFeature -Online -FeatureName $feature -ErrorAction Stop
                AddRow 'Windows isteğe bağlı özelliği' $feature ([string]$info.State) 'Salt okunur; değişiklik yapılmadı.'
            } catch { AddRow 'Windows isteğe bağlı özelliği' $feature 'Denetlenemedi' $_.Exception.Message }
        }
        try {
            $guard = Get-CimInstance -Namespace 'root\Microsoft\Windows\DeviceGuard' -ClassName Win32_DeviceGuard -ErrorAction Stop
            if ($null -eq $guard -or $null -eq $guard.VirtualizationBasedSecurityStatus) {
                $vbs = 'Bilinmiyor'
            } else {
                $vbs = switch ([int]$guard.VirtualizationBasedSecurityStatus) {
                    0 { 'Etkin değil' }
                    1 { 'Etkinleştirilmiş, çalışmıyor' }
                    2 { 'Çalışıyor' }
                    default { 'Bilinmiyor' }
                }
            }
            AddRow 'Windows güvenliği' 'Sanallaştırma tabanlı güvenlik' $vbs 'Win32_DeviceGuard raporu; ayar değiştirilmedi.'
            if ($null -eq $guard -or $null -eq $guard.PSObject.Properties['SecurityServicesRunning'] -or
                $null -eq $guard.PSObject.Properties['SecurityServicesConfigured']) {
                $hvci = 'Bilinmiyor'
            } elseif (@($guard.SecurityServicesRunning) -contains 2) {
                $hvci = 'Çalışıyor'
            } elseif (@($guard.SecurityServicesConfigured) -contains 2) {
                $hvci = 'Yapılandırılmış, çalışmıyor'
            } else {
                $hvci = 'Çalışmıyor veya yapılandırılmamış'
            }
            AddRow 'Windows güvenliği' 'Bellek bütünlüğü (HVCI)' $hvci 'Win32_DeviceGuard raporu; ayar değiştirilmedi.'
        } catch {
            AddRow 'Windows güvenliği' 'Sanallaştırma tabanlı güvenlik' 'Denetlenemedi' $_.Exception.Message
            AddRow 'Windows güvenliği' 'Bellek bütünlüğü (HVCI)' 'Denetlenemedi' $_.Exception.Message
        }
        try {
            $driver = @(Get-CimInstance -ClassName Win32_SystemDriver -Filter "Name='GLABoxSup'" -ErrorAction Stop)
            if ($driver.Count -gt 0) {
                AddRow 'GameLoop sürücüsü' 'GLABoxSup' ([string]$driver[0].State) 'Windows sistem sürücüsü hizmet kaydı.'
            } else {
                AddRow 'GameLoop sürücüsü' 'GLABoxSup' 'Hizmet kaydı bulunamadı' 'Bu adla kayıt bulunmadı; farklı sürümlerde sürücü adı değişebilir.'
            }
        } catch { AddRow 'GameLoop sürücüsü' 'GLABoxSup' 'Denetlenemedi' $_.Exception.Message }
        try {
            $os = Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop
            AddRow 'Windows' ([string]$os.Caption) ([string]$os.Version) ("Derleme: " + $os.BuildNumber)
        } catch { AddRow 'Windows' 'İşletim sistemi' 'Denetlenemedi' $_.Exception.Message }
        try {
            $video = @(Get-CimInstance -ClassName Win32_VideoController -ErrorAction Stop)
            if ($video.Count -eq 0) {
                AddRow 'Ekran modu' 'Video bağdaştırıcısı' 'Bilinmiyor' 'Windows ekran modu bildirmedi.'
            }
            foreach ($adapter in $video) {
                if ($adapter.CurrentRefreshRate -gt 1 -and $adapter.CurrentHorizontalResolution -gt 0 -and $adapter.CurrentVerticalResolution -gt 0) {
                    $mode = '{0} x {1}, {2} Hz' -f $adapter.CurrentHorizontalResolution, $adapter.CurrentVerticalResolution, $adapter.CurrentRefreshRate
                    AddRow 'Ekran modu' ([string]$adapter.Name) $mode 'Bağdaştırıcının WMI ile bildirilen geçerli modu; maksimum yenileme hızı değildir.'
                } else {
                    AddRow 'Ekran modu' ([string]$adapter.Name) 'Bilinmiyor' 'WMI geçerli çözünürlük veya yenileme hızını bildirmedi.'
                }
            }
        } catch { AddRow 'Ekran modu' 'Video bağdaştırıcısı' 'Denetlenemedi' $_.Exception.Message }
        ConvertTo-Json -InputObject @($rows.ToArray()) -Depth 4 -Compress
        """;

    public IReadOnlyList<InventoryRow> ReadStatus()
    {
        try
        {
            var executable = Path.Combine(
                Environment.SystemDirectory,
                "WindowsPowerShell", "v1.0", "powershell.exe");
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                ArgumentList = { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", Query },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            });
            if (process is null)
            {
                throw new InvalidOperationException("Windows sistem sorgusu başlatılamadı.");
            }

            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30000))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("Windows sistem sorgusu 30 saniyede tamamlanmadı.");
            }

            var output = outputTask.GetAwaiter().GetResult();
            var error = errorTask.GetAwaiter().GetResult();
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Windows sistem sorgusu başarısız: {error.Trim()}");
            }

            var rows = JsonSerializer.Deserialize<List<InventoryRow>>(output);
            return rows is { Count: > 0 }
                ? rows
                : throw new InvalidDataException("Windows sistem sorgusu sonuç döndürmedi.");
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or
                                           TimeoutException or System.ComponentModel.Win32Exception or JsonException)
        {
            return [new InventoryRow("Windows sistem durumu", "Salt okunur sorgu", "Denetlenemedi", exception.Message)];
        }
    }
}
