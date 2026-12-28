param(
    [switch]$ValidateOnly
)

$ErrorActionPreference = "Stop"
$SourceDirectory = Join-Path $PSScriptRoot "GLSuite"
$UploadDirectory = Join-Path $PSScriptRoot "GLSuiteUpload"
$TargetDirectory = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)) "GL Performance Suite"
$DependencyManifests = @(
    "GLPerfomanceSuite.deps.json",
    "GLPerfomanceSuite.Guard.deps.json",
    "GLPerfomanceSuite.FrameGen.deps.json",
    "GLSuite.Scaler.deps.json",
    "GLSuite.OpenGLHost.deps.json"
)
$EntryPointFiles = @(
    "GLSuite.Scaler.exe",
    "GLSuite.Scaler.runtimeconfig.json",
    "PresentMon.exe",
    "PawnIO_setup.exe",
    "PresentMon.LICENSE.txt",
    "HardwareSensors.NOTICE.txt",
    "LibreHardwareMonitor.LICENSE.txt",
    "LibreHardwareMonitor.NOTICES.txt",
    "GLSuite.Scaler.dll",
    "GLSuite.Scaler.deps.json",
    "GLSuite.integrity",
    "GLSuite.OpenGL.x86.dll",
    "GLSuite.OpenGLHost.dll",
    "GLSuite.OpenGLHost.deps.json",
    "GLSuite.OpenGLHost.runtimeconfig.json",
    "GLPerfomanceSuite.Guard.dll",
    "GLPerfomanceSuite.Guard.exe",
    "GLPerfomanceSuite.Guard.deps.json",
    "GLPerfomanceSuite.Guard.runtimeconfig.json",
    "GLPerfomanceSuite.FrameGen.dll",
    "GLPerfomanceSuite.FrameGen.exe",
    "GLPerfomanceSuite.FrameGen.deps.json",
    "GLPerfomanceSuite.FrameGen.runtimeconfig.json"
)

function Resolve-PackageFile {
    param([Parameter(Mandatory = $true)][string]$FileName)

    foreach ($directory in @($UploadDirectory, $SourceDirectory, $PSScriptRoot)) {
        $candidate = Join-Path $directory $FileName
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return $candidate
        }
    }

    return $null
}

$requiredFiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$runtimeFiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($file in $EntryPointFiles) {
    $requiredFiles.Add($file) | Out-Null
}

foreach ($manifest in $DependencyManifests) {
    $manifestPath = Resolve-PackageFile $manifest
    if ($null -eq $manifestPath) {
        throw "Eksik GLSuite bağımlılık manifesti: $manifest"
    }

    $dependencyData = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $targetName = $dependencyData.runtimeTarget.name
    $target = $dependencyData.targets.$targetName
    if ($null -eq $target) {
        throw "GLSuite bağımlılık hedefi bulunamadı: $manifest ($targetName)"
    }

    foreach ($package in $target.PSObject.Properties) {
        $isRuntimePackage = $package.Name.StartsWith("runtimepack.")
        foreach ($assetType in @("runtime", "native", "runtimeTargets")) {
            $assetList = $package.Value.$assetType
            if ($null -eq $assetList) {
                continue
            }

            foreach ($asset in $assetList.PSObject.Properties) {
                if ($assetType -eq "runtimeTargets" -and
                    $asset.Value.assetType -notin @("runtime", "native")) {
                    continue
                }

                $name = [IO.Path]::GetFileName($asset.Name)
                if ([string]::IsNullOrWhiteSpace($name) -or $name -eq "_._") {
                    continue
                }

                if ($package.Name.StartsWith("GLPerfomanceSuite/") -and
                    $name -eq "GLPerfomanceSuite.dll") {
                    continue
                }

                # Diagnostic DACs from the supplied .NET 10.0.15 runtime are not needed to run GLSuite.
                if ($name -like "mscordaccore*.dll") {
                    continue
                }

                if ($isRuntimePackage) {
                    $runtimeFiles.Add($name) | Out-Null
                }
                else {
                    $requiredFiles.Add($name) | Out-Null
                }
            }
        }
    }
}

$RequiredFiles = @($requiredFiles | Sort-Object)
$RuntimeFiles = @($runtimeFiles | Sort-Object)
foreach ($file in $RequiredFiles) {
    if ($null -eq (Resolve-PackageFile $file)) {
        throw "Eksik paket dosyası: $file"
    }
}

foreach ($runtimeFile in $RuntimeFiles) {
    if ($null -eq (Resolve-PackageFile $runtimeFile)) {
        throw "Self-contained .NET runtime dosyası eksik: $runtimeFile"
    }
}

if ($ValidateOnly) {
    Write-Host "GLSuite paketi doğrulandı: $($RequiredFiles.Count) bağımlılık dosyası, $($RuntimeFiles.Count) runtime dosyası."
    return
}

Write-Host "GLSuite kurulumu hazırlanıyor..."
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $scriptArgument = '"' + $PSCommandPath + '"'
    $process = Start-Process -FilePath "powershell.exe" -Verb RunAs -Wait -PassThru `
        -ArgumentList @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $scriptArgument)
    exit $process.ExitCode
}

New-Item -ItemType Directory -Force -Path $TargetDirectory | Out-Null
$targetItem = Get-Item -LiteralPath $TargetDirectory -Force
if (($targetItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
    throw "GLSuite kurulum klasörü bağlantı/junction olamaz: $TargetDirectory"
}

foreach ($file in $RequiredFiles) {
    $sourcePath = Resolve-PackageFile $file
    $destinationPath = Join-Path $TargetDirectory $file
    if (-not [string]::Equals(
            [IO.Path]::GetFullPath($sourcePath),
            [IO.Path]::GetFullPath($destinationPath),
            [StringComparison]::OrdinalIgnoreCase)) {
        Copy-Item -LiteralPath $sourcePath -Destination $destinationPath -Force
    }
}

foreach ($runtimeFile in $RuntimeFiles) {
    $runtimeSource = Resolve-PackageFile $runtimeFile
    Copy-Item -LiteralPath $runtimeSource -Destination (Join-Path $TargetDirectory $runtimeFile) -Force
}

$guardStatus = "GLSuite runtime bağımlılıkları kuruldu; .NET tanılama DAC dosyaları güvenlik nedeniyle atlandı. Windows çalışma doğrulaması yapılmadı."
$state = [ordered]@{
    InstalledAtUtc = [DateTime]::UtcNow.ToString("o")
    InstallDirectory = $TargetDirectory
    Version = "1.1.93"
    RequiredFiles = $RequiredFiles
    GuardFilesInstalled = $true
    GuardExecutionValidated = $false
    GuardStatus = $guardStatus
    RuntimeFilesInstalled = $RuntimeFiles.Count
}
$state | ConvertTo-Json -Depth 4 |
    Set-Content -LiteralPath (Join-Path $TargetDirectory "GLSuite-installation-state.json") -Encoding utf8

Write-Host "GLSuite dosyaları kuruldu: $TargetDirectory"
Write-Warning $guardStatus
