<#
.SYNOPSIS
    Offline Build Packager for NGC Telemetry Agent
.DESCRIPTION
    Builds a 100% self-contained single-file Windows x64 binary into 'agent/dist/'
    without modifying 'public/scripts/', and generates 'Deploy-ToServer.bat'
    to move the built binary and manifest to 'C:\inetpub\wwwroot\NGCDashboard\public\scripts\update' on the server.
#>

[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$OutputDir = ""
)

try {
    if ((Get-ExecutionPolicy -Scope Process) -ne "Bypass") {
        Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force -ErrorAction SilentlyContinue
    }
} catch { }

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot "dist"))
}

$ErrorActionPreference = "Stop"

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "   NGC Telemetry Agent - Offline Build Packager           " -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan

# 1. Check for dotnet SDK
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Error "The .NET SDK ('dotnet') is not found on this machine. Please install .NET 9 SDK."
    Exit 1
}

# 2. Terminate any running local agent before compiling
Get-Process -Name "NGCTelemetryAgent" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

$dotnetVersion = & dotnet --version
Write-Host "Found .NET SDK: $dotnetVersion" -ForegroundColor Green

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

# Clean previous build output
if (Test-Path $OutputDir) {
    Remove-Item -Path $OutputDir -Recurse -Force
}
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null

$tempBin = Join-Path $OutputDir "_bld_bin"
$tempObj = Join-Path $OutputDir "_bld_obj"

Write-Host "Building self-contained single-file binary for $Runtime ($Configuration)..." -ForegroundColor Yellow

# 3. Compile & Publish Self-Contained Executable directly into OutputDir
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
    "-o", $OutputDir
)
if ($useOfflineSource) {
    Write-Host "Using offline NuGet package source: $localNugetDir" -ForegroundColor Cyan
    $publishArgs += @("--source", $localNugetDir)
}

& dotnet @publishArgs

# Clean intermediate compile artifacts
Remove-Item -Path $tempBin, $tempObj -Recurse -Force -ErrorAction SilentlyContinue

if ($LASTEXITCODE -ne 0) {
    Write-Error "dotnet publish failed with exit code $LASTEXITCODE."
    Exit $LASTEXITCODE
}

# 4. Verify Built Binary
$builtExe = Join-Path $OutputDir "NGCTelemetryAgent.exe"
if (-not (Test-Path $builtExe)) {
    Write-Error "Published executable not found at: $builtExe"
    Exit 1
}

$exeItem = Get-Item $builtExe
$fileSizeMB = [math]::Round(($exeItem.Length / 1MB), 2)
$exeHash = (Get-FileHash -Path $builtExe -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Host "Successfully compiled standalone binary ($fileSizeMB MB): $builtExe" -ForegroundColor Green

# 5. Generate Update Manifest in OutputDir
$manifestDestination = Join-Path $OutputDir "agent-manifest.json"
$manifestObj = [ordered]@{
    version      = $agentVersion
    sha256       = $exeHash
    size_bytes   = [long]$exeItem.Length
    built_at     = (Get-Date).ToUniversalTime().ToString("o")
    download_url = "/scripts/update/NGCTelemetryAgent.exe"
}
$manifestObj | ConvertTo-Json -Depth 3 | Set-Content -Path $manifestDestination -Encoding UTF8

# 6. Compress Zip in OutputDir
$zipDestination = Join-Path $OutputDir "NGCTelemetryAgent.zip"
for ($attempt = 1; $attempt -le 5; $attempt++) {
    try {
        Start-Sleep -Milliseconds (400 * $attempt)
        Compress-Archive -Path $builtExe -DestinationPath $zipDestination -CompressionLevel Optimal -Force
        break
    } catch {
        if ($attempt -eq 5) {
            Write-Warning "Zip packaging skipped due to file lock."
        }
    }
}

# 6b. Download PawnIO_setup.exe (or copy from agent\packages\ if offline)
$pawnIoDestination = Join-Path $OutputDir "PawnIO_setup.exe"
$pawnIoCached = Join-Path $localNugetDir "PawnIO_setup.exe"
$pawnIoUrl = "https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe"

if (Test-Path $pawnIoCached) {
    Copy-Item -Path $pawnIoCached -Destination $pawnIoDestination -Force
    Write-Host "Copied cached PawnIO_setup.exe from $localNugetDir" -ForegroundColor Cyan
} else {
    try {
        Write-Host "Downloading official PawnIO_setup.exe..." -ForegroundColor Yellow
        Invoke-WebRequest -Uri $pawnIoUrl -OutFile $pawnIoDestination -UseBasicParsing -TimeoutSec 30 -ErrorAction Stop
        if ((Test-Path $pawnIoDestination) -and (Get-Item $pawnIoDestination).Length -gt 100000) {
            Write-Host "Downloaded PawnIO_setup.exe ($(([math]::Round((Get-Item $pawnIoDestination).Length / 1MB, 2))) MB)" -ForegroundColor Green
        } else {
            Remove-Item -Path $pawnIoDestination -Force -ErrorAction SilentlyContinue
            Write-Warning "Downloaded PawnIO_setup.exe was invalid."
        }
    } catch {
        Remove-Item -Path $pawnIoDestination -Force -ErrorAction SilentlyContinue
        Write-Warning "Could not download PawnIO_setup.exe (offline?): $($_.Exception.Message)"
    }
}

# 7. Generate 1-Click Server Deploy Script (Deploy-ToServer.bat)
$deployBatPath = Join-Path $OutputDir "Deploy-ToServer.bat"
$deployBatContent = @"
@echo off
setlocal
set "SRC_DIR=%~dp0"
set "IIS_SCRIPTS=C:\inetpub\wwwroot\NGCDashboard\public\scripts"
set "IIS_UPDATE=%IIS_SCRIPTS%\update"

echo ==========================================================
echo   NGC Telemetry Agent v$agentVersion - Deploy to IIS Server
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
    echo [ERROR] Failed to copy NGCTelemetryAgent.exe to %IIS_UPDATE% ^(Run as Administrator?^)
    pause
    exit /b 1
)
del /F /Q "%SRC_DIR%NGCTelemetryAgent.exe" >NUL 2>&1

if exist "%SRC_DIR%agent-manifest.json" (
    copy /Y "%SRC_DIR%agent-manifest.json" "%IIS_UPDATE%\agent-manifest.json" >NUL
    if errorlevel 1 (
        echo [ERROR] Failed to copy agent-manifest.json to %IIS_UPDATE%
        pause
        exit /b 1
    )
    del /F /Q "%SRC_DIR%agent-manifest.json" >NUL 2>&1
)

if exist "%SRC_DIR%PawnIO_setup.exe" (
    copy /Y "%SRC_DIR%PawnIO_setup.exe" "%IIS_SCRIPTS%\PawnIO_setup.exe" >NUL
    if errorlevel 1 (
        echo [ERROR] Failed to copy PawnIO_setup.exe to %IIS_SCRIPTS%
        pause
        exit /b 1
    )
    del /F /Q "%SRC_DIR%PawnIO_setup.exe" >NUL 2>&1
    icacls "%IIS_SCRIPTS%\PawnIO_setup.exe" /inheritance:e >NUL 2>&1
    icacls "%IIS_SCRIPTS%\PawnIO_setup.exe" /reset >NUL 2>&1
    icacls "%IIS_SCRIPTS%\PawnIO_setup.exe" /grant "IIS_IUSRS:R" /grant "IUSR:R" /grant "Users:R" >NUL 2>&1
)

REM Ensure inherited NTFS permissions and grant IIS Anonymous/AppPool read access (prevents IIS 401.3)
icacls "%IIS_UPDATE%" /inheritance:e /T >NUL 2>&1
icacls "%IIS_UPDATE%" /reset /T >NUL 2>&1
icacls "%IIS_UPDATE%" /grant "IIS_IUSRS:(OI)(CI)R" /grant "IUSR:(OI)(CI)R" /grant "Users:(OI)(CI)R" /T >NUL 2>&1

echo [SUCCESS] Moved NGCTelemetryAgent v$agentVersion to:
echo   %IIS_UPDATE%\NGCTelemetryAgent.exe
echo   %IIS_UPDATE%\agent-manifest.json
if exist "%IIS_SCRIPTS%\PawnIO_setup.exe" (
    echo   %IIS_SCRIPTS%\PawnIO_setup.exe
)
echo.
pause
"@
Set-Content -Path $deployBatPath -Value $deployBatContent -Encoding ASCII

Write-Host "`n==========================================================" -ForegroundColor Cyan
Write-Host "   Build Complete! Output in: $OutputDir" -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "  1. $builtExe" -ForegroundColor White
Write-Host "  2. $manifestDestination" -ForegroundColor White
Write-Host "  3. $zipDestination" -ForegroundColor White
Write-Host "  4. $deployBatPath" -ForegroundColor White
if (Test-Path $pawnIoDestination) {
    Write-Host "  5. $pawnIoDestination" -ForegroundColor White
}
Write-Host "`nCopy this folder to the server and run 'Deploy-ToServer.bat'." -ForegroundColor Yellow
