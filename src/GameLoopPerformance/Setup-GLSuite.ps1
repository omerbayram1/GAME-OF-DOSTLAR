$ErrorActionPreference = "Stop"
$SourceDirectory = Join-Path $PSScriptRoot "GLSuite"
$TargetDirectory = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)) "GL Performance Suite"
$RequiredFiles = @(
    "GLSuite.Scaler.dll",
    "GLSuite.Scaler.deps.json",
    "GLSuite.integrity",
    "GLPerfomanceSuite.Core.dll",
    "GLPerfomanceSuite.Contracts.dll",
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
    "GLPerfomanceSuite.FrameGen.runtimeconfig.json",
    "GLPerfomanceSuite.runtimeconfig.json",
    "Microsoft.Windows.SDK.NET.dll",
    "WinRT.Runtime.dll",
    "BlackSharp.Core.dll",
    "DiskInfoToolkit.dll",
    "HidSharp.dll",
    "LibreHardwareMonitorLib.dll",
    "Mono.Posix.NETStandard.dll",
    "MonoPosixHelper.dll",
    "libMonoPosixHelper.dll",
    "RAMSPDToolkit-NDD.dll",
    "System.CodeDom.dll",
    "System.IO.Ports.dll",
    "System.Management.dll",
    "SharpGen.Runtime.dll",
    "SharpGen.Runtime.COM.dll",
    "Vortice.D3DCompiler.dll",
    "Vortice.Direct2D1.dll",
    "Vortice.Direct3D11.dll",
    "Vortice.DirectComposition.dll",
    "Vortice.DirectX.dll",
    "Vortice.DXGI.dll",
    "Vortice.Mathematics.dll"
)

Write-Host "GLSuite kurulumu hazırlanıyor..."
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $scriptArgument = '"' + $PSCommandPath + '"'
    $process = Start-Process -FilePath "powershell.exe" -Verb RunAs -Wait -PassThru `
        -ArgumentList @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $scriptArgument)
    exit $process.ExitCode
}

foreach ($file in $RequiredFiles) {
    $path = Join-Path $SourceDirectory $file
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Eksik paket dosyası: $file"
    }
}

$runtimeFiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($manifest in @(
    "GLPerfomanceSuite.Guard.deps.json",
    "GLPerfomanceSuite.FrameGen.deps.json",
    "GLSuite.Scaler.deps.json",
    "GLSuite.OpenGLHost.deps.json"
)) {
    $manifestPath = Join-Path $SourceDirectory $manifest
    $dependencyData = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $targetName = $dependencyData.runtimeTarget.name
    $runtimePackages = $dependencyData.targets.$targetName.PSObject.Properties |
        Where-Object { $_.Name.StartsWith("runtimepack.") }
    foreach ($package in $runtimePackages) {
        foreach ($assetType in @("runtime", "native")) {
            $assetList = $package.Value.$assetType
            if ($null -eq $assetList) {
                continue
            }

            foreach ($asset in $assetList.PSObject.Properties) {
                $name = [IO.Path]::GetFileName($asset.Name)
                if ([string]::IsNullOrWhiteSpace($name)) {
                    continue
                }

                # The supplied .NET 10.0.15 runtime pack is vulnerable; its diagnostic DAC is not needed to run GLSuite.
                if ($name -like "mscordaccore_amd64_amd64_*.dll") {
                    continue
                }

                $runtimeFiles.Add($name) | Out-Null
            }
        }
    }
}

foreach ($runtimeFile in $runtimeFiles) {
    $runtimeSource = Join-Path $PSScriptRoot $runtimeFile
    if (-not (Test-Path -LiteralPath $runtimeSource -PathType Leaf)) {
        $runtimeSource = Join-Path $SourceDirectory $runtimeFile
    }

    if (-not (Test-Path -LiteralPath $runtimeSource -PathType Leaf)) {
        throw "Self-contained .NET runtime dosyası eksik: $runtimeFile"
    }
}

New-Item -ItemType Directory -Force -Path $TargetDirectory | Out-Null
$targetItem = Get-Item -LiteralPath $TargetDirectory -Force
if (($targetItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
    throw "Guard kurulum klasörü bağlantı/junction olamaz: $TargetDirectory"
}

foreach ($file in $RequiredFiles) {
    $sourcePath = Join-Path $SourceDirectory $file
    $destinationPath = Join-Path $TargetDirectory $file
    if (-not [string]::Equals(
            [IO.Path]::GetFullPath($sourcePath),
            [IO.Path]::GetFullPath($destinationPath),
            [StringComparison]::OrdinalIgnoreCase)) {
        Copy-Item -LiteralPath $sourcePath -Destination $destinationPath -Force
    }
}

foreach ($runtimeFile in $runtimeFiles) {
    $runtimeSource = Join-Path $PSScriptRoot $runtimeFile
    if (-not (Test-Path -LiteralPath $runtimeSource -PathType Leaf)) {
        $runtimeSource = Join-Path $SourceDirectory $runtimeFile
    }

    Copy-Item -LiteralPath $runtimeSource -Destination (Join-Path $TargetDirectory $runtimeFile) -Force
}

$guardStatus = "GLSuite runtime bağımlılıkları kuruldu; eski .NET 10.0.15 tanılama DAC dosyası güvenlik nedeniyle atlandı. Windows çalışma doğrulaması yapılmadı."
$state = [ordered]@{
    InstalledAtUtc = [DateTime]::UtcNow.ToString("o")
    InstallDirectory = $TargetDirectory
    Version = "1.1.93"
    RequiredFiles = $RequiredFiles
    GuardFilesInstalled = $true
    GuardExecutionValidated = $false
    GuardStatus = $guardStatus
    RuntimeFilesInstalled = $runtimeFiles.Count
}
$state | ConvertTo-Json -Depth 4 |
    Set-Content -LiteralPath (Join-Path $TargetDirectory "GLSuite-installation-state.json") -Encoding utf8

Write-Host "GLSuite dosyaları kuruldu: $TargetDirectory"
Write-Warning $guardStatus
