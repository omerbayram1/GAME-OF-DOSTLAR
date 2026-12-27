param(
    [string]$TargetDirectory = (Join-Path $env:LOCALAPPDATA "GameLoopPerformance")
)

$ErrorActionPreference = "Stop"
$SourceDirectory = Join-Path $PSScriptRoot "GLSuite"
$RequiredFiles = @(
    "GLSuite.Scaler.dll",
    "GLSuite.Scaler.deps.json",
    "GLSuite.integrity",
    "GLSuite.OpenGL.x86.dll",
    "GLSuite.OpenGLHost.dll",
    "GLSuite.OpenGLHost.deps.json",
    "GLSuite.OpenGLHost.runtimeconfig.json",
    "GLPerfomanceSuite.Guard.dll",
    "GLPerfomanceSuite.Guard.deps.json",
    "GLPerfomanceSuite.Guard.runtimeconfig.json",
    "GLPerfomanceSuite.runtimeconfig.json"
)
$TargetDirectory = [IO.Path]::GetFullPath($TargetDirectory)

Write-Host "GLSuite kurulumu hazırlanıyor..."
foreach ($file in $RequiredFiles) {
    $path = Join-Path $SourceDirectory $file
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Eksik paket dosyası: $file"
    }
}

$glSuiteTarget = Join-Path $TargetDirectory "GLSuite"
New-Item -ItemType Directory -Force -Path $glSuiteTarget | Out-Null
foreach ($file in $RequiredFiles) {
    Copy-Item -LiteralPath (Join-Path $SourceDirectory $file) `
        -Destination (Join-Path $glSuiteTarget $file) `
        -Force
}

$corePath = Join-Path $glSuiteTarget "GLPerfomanceSuite.Core.dll"
$guardReady = Test-Path -LiteralPath $corePath -PathType Leaf
$state = [ordered]@{
    InstalledAtUtc = [DateTime]::UtcNow.ToString("o")
    InstallDirectory = $glSuiteTarget
    Version = "1.1.93"
    RequiredFiles = $RequiredFiles
    GuardReady = $guardReady
    GuardStatus = if ($guardReady) {
        "Hazır"
    } else {
        "GLPerfomanceSuite.Core.dll eksik; Guard etkinleştirilmedi."
    }
}
$state | ConvertTo-Json -Depth 4 |
    Set-Content -LiteralPath (Join-Path $glSuiteTarget "installation-state.json") -Encoding utf8

Write-Host "GLSuite dosyaları kuruldu: $glSuiteTarget"
if (-not $guardReady) {
    Write-Warning "Guard bağımlılığı için GLPerfomanceSuite.Core.dll ayrıca sağlanmalı; GLSuite temel dosyaları kuruldu."
}
