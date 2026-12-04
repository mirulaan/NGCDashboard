<#
.SYNOPSIS
    One-Click Build & Distribution Packager for NGC Telemetry Agent
.DESCRIPTION
    Builds a 100% self-contained single-file Windows x64 binary (no .NET runtime needed on target edge PCs).
    Runs 100% OFFLINE without any internet connection (all framework references are built-in, zero NuGet packages).
    Places the resulting binary and compressed zip package into 'public/scripts/' on the Plant Server or dev PC.
#>

[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$OutputDir = ""
)

# 0. Ensure ExecutionPolicy is bypassed for this process
try {
    if ((Get-ExecutionPolicy -Scope Process) -ne "Bypass") {
        Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force -ErrorAction SilentlyContinue
    }
} catch { }

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot "..\public\scripts"))
}

$ErrorActionPreference = "Stop"

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "   NGC Telemetry Agent - Offline Distribution Builder     " -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan

# 1. Check for dotnet SDK
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Error "The .NET SDK ('dotnet') is not found on this machine. Please install .NET 9 SDK (offline installer available at https://dotnet.microsoft.com/download/dotnet/9.0)."
    Exit 1
}

# 2. Terminate any running local agent before compiling to prevent file locking
Get-Process -Name "NGCTelemetryAgent" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

$dotnetVersion = & dotnet --version
Write-Host "Found .NET SDK: $dotnetVersion" -ForegroundColor Green

# 2. Resolve Paths
$projectPath = "$PSScriptRoot\NGCTelemetryAgent\NGCTelemetryAgent.csproj"
if (-not (Test-Path $projectPath)) {
    Write-Error "Project file not found at: $projectPath"
    Exit 1
}

$rootVersionFile = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot "..\VERSION"))
$agentVersion = if (Test-Path $rootVersionFile) { (Get-Content $rootVersionFile -Raw).Trim() } else { "1.0.2" }
Write-Host "Target Agent Version (from VERSION): $agentVersion" -ForegroundColor Green

$localNugetDir = Join-Path $PSScriptRoot "packages"
$useOfflineSource = (Test-Path $localNugetDir) -and (@(Get-ChildItem -Path $localNugetDir -Filter "*.nupkg" -ErrorAction SilentlyContinue).Count -gt 0)

$stagingDir = Join-Path $OutputDir "agent_build"
$updateDir = Join-Path $OutputDir "update"
$zipDestination = Join-Path $OutputDir "NGCTelemetryAgent.zip"
$standaloneExeDestination = Join-Path $OutputDir "NGCTelemetryAgent.exe"
$updateExeDestination = Join-Path $updateDir "NGCTelemetryAgent.exe"
$manifestDestination = Join-Path $updateDir "agent-manifest.json"

# Clean previous staging
if (Test-Path $stagingDir) {
    Remove-Item -Path $stagingDir -Recurse -Force
}
New-Item -ItemType Directory -Path $stagingDir -Force | Out-Null

Write-Host "Building self-contained single-file binary for $Runtime ($Configuration)..." -ForegroundColor Yellow

$tempBin = Join-Path $stagingDir "bld_bin"
$tempObj = Join-Path $stagingDir "bld_obj"

# 3. Compile & Publish Self-Contained Executable (Isolate build output to avoid file locks)
$publishArgs = @(
    "publish", $projectPath,
    "-c", $Configuration,
    "-r", $Runtime,
    "--self-contained", "true",
    "-p:Version=$agentVersion",
    "-p:PublishSingleFile=true",
    "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:EnableCompressionInSingleFile=true",
    "-p:BaseOutputPath=$tempBin\",
    "-p:IntermediateOutputPath=$tempObj\",
    "-o", $stagingDir
)
if ($useOfflineSource) {
    Write-Host "Using offline NuGet package source: $localNugetDir" -ForegroundColor Cyan
    $publishArgs += @("--source", $localNugetDir)
}

& dotnet @publishArgs

# Clean intermediate compile artifacts from staging before packaging
Remove-Item -Path $tempBin, $tempObj -Recurse -Force -ErrorAction SilentlyContinue

if ($LASTEXITCODE -ne 0) {
    Write-Error "dotnet publish failed with exit code $LASTEXITCODE."
    Exit $LASTEXITCODE
}

# 4. Verify Built Binary
$builtExe = Join-Path $stagingDir "NGCTelemetryAgent.exe"
if (-not (Test-Path $builtExe)) {
    Write-Error "Published executable not found at: $builtExe"
    Exit 1
}

$fileSizeMB = [math]::Round(((Get-Item $builtExe).Length / 1MB), 2)
Write-Host "Successfully compiled standalone binary ($fileSizeMB MB): $builtExe" -ForegroundColor Green

# 5. Copy Standalone Binary to public/scripts/ and public/scripts/update/
Copy-Item -Path $builtExe -Destination $standaloneExeDestination -Force
Write-Host "Copied binary to: $standaloneExeDestination" -ForegroundColor Cyan

if (-not (Test-Path $updateDir)) {
    New-Item -ItemType Directory -Path $updateDir -Force | Out-Null
}
Copy-Item -Path $builtExe -Destination $updateExeDestination -Force

$exeItem = Get-Item $updateExeDestination
$exeHash = (Get-FileHash -Path $updateExeDestination -Algorithm SHA256).Hash.ToLowerInvariant()
$manifestObj = [ordered]@{
    version      = $agentVersion
    sha256       = $exeHash
    size_bytes   = [long]$exeItem.Length
    built_at     = (Get-Date).ToUniversalTime().ToString("o")
    download_url = "/scripts/update/NGCTelemetryAgent.exe"
}
$manifestObj | ConvertTo-Json -Depth 3 | Set-Content -Path $manifestDestination -Encoding UTF8
Write-Host "Generated update manifest: $manifestDestination (SHA-256: $exeHash)" -ForegroundColor Cyan

# 6. Compress into Distribution Zip
if (Test-Path $zipDestination) {
    Remove-Item -Path $zipDestination -Force -ErrorAction SilentlyContinue
}

Write-Host "Compressing distribution zip package..." -ForegroundColor Yellow
$compressSuccess = $false
for ($attempt = 1; $attempt -le 5; $attempt++) {
    try {
        Start-Sleep -Milliseconds (600 * $attempt)
        Compress-Archive -Path "$stagingDir\*" -DestinationPath $zipDestination -CompressionLevel Optimal
        $compressSuccess = $true
        break
    } catch {
        Write-Warning "Compress-Archive attempt $attempt locked. Retrying in 1s..."
        Start-Sleep -Seconds 1
    }
}
if (-not $compressSuccess) {
    Write-Warning "Zip packaging skipped due to file lock. Standalone binary is available at $standaloneExeDestination."
}

$zipSizeMB = [math]::Round(((Get-Item $zipDestination).Length / 1MB), 2)
Write-Host "Successfully generated distribution package ($zipSizeMB MB): $zipDestination" -ForegroundColor Green

# 7. Generate 1-Click Server Copy Script (public/scripts/update/Copy-ToServer.bat)
$copyScriptDestination = Join-Path $updateDir "Copy-ToServer.bat"
$copyBatContent = @"
@echo off
setlocal
set "SRC_DIR=%~dp0"
set "IIS_SCRIPTS=C:\inetpub\wwwroot\NGCDashboard\public\scripts"
set "IIS_UPDATE=%IIS_SCRIPTS%\update"

echo ==========================================================
echo   NGC Telemetry Agent v$agentVersion - Server Deploy Copy
echo ==========================================================
echo Source:      %SRC_DIR%
echo Destination: %IIS_UPDATE%
echo.

if not exist "%SRC_DIR%NGCTelemetryAgent.exe" (
    echo [ERROR] NGCTelemetryAgent.exe not found in %SRC_DIR%
    pause
    exit /b 1
)

if not exist "%IIS_UPDATE%" (
    mkdir "%IIS_UPDATE%"
)

copy /Y "%SRC_DIR%NGCTelemetryAgent.exe" "%IIS_UPDATE%\NGCTelemetryAgent.exe" >NUL
if errorlevel 1 (
    echo [ERROR] Failed to copy NGCTelemetryAgent.exe to %IIS_UPDATE% (Run as Administrator?)
    pause
    exit /b 1
)

if exist "%SRC_DIR%agent-manifest.json" (
    copy /Y "%SRC_DIR%agent-manifest.json" "%IIS_UPDATE%\agent-manifest.json" >NUL
    if errorlevel 1 (
        echo [ERROR] Failed to copy agent-manifest.json to %IIS_UPDATE%
        pause
        exit /b 1
    )
)

copy /Y "%SRC_DIR%NGCTelemetryAgent.exe" "%IIS_SCRIPTS%\NGCTelemetryAgent.exe" >NUL
if errorlevel 1 (
    echo [WARNING] Failed to update %IIS_SCRIPTS%\NGCTelemetryAgent.exe
)

echo [SUCCESS] Deployed NGCTelemetryAgent v$agentVersion
echo   - %IIS_UPDATE%\NGCTelemetryAgent.exe
echo   - %IIS_UPDATE%\agent-manifest.json
echo   - %IIS_SCRIPTS%\NGCTelemetryAgent.exe
echo.
pause
"@
Set-Content -Path $copyScriptDestination -Value $copyBatContent -Encoding ASCII
Write-Host "Generated 1-click server copy script: $copyScriptDestination" -ForegroundColor Cyan

# 8. Clean Staging
Remove-Item -Path $stagingDir -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "`n==========================================================" -ForegroundColor Cyan
Write-Host "   Offline Distribution Build Complete!                   " -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "Artifacts ready in 'public/scripts/':" -ForegroundColor Green
Write-Host "  1. $zipDestination" -ForegroundColor White
Write-Host "  2. $standaloneExeDestination" -ForegroundColor White
Write-Host "  3. $updateExeDestination" -ForegroundColor White
Write-Host "  4. $manifestDestination" -ForegroundColor White
Write-Host "  5. $copyScriptDestination" -ForegroundColor White
Write-Host "`nBuild complete. Artifacts are ready in 'public/scripts/'." -ForegroundColor Yellow
Write-Host "This build runs 100% offline without needing internet access." -ForegroundColor Yellow
