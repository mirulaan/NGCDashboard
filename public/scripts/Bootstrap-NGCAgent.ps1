<#
.SYNOPSIS
    Zero-Touch Bootstrap & Migration Script for NGC Telemetry Agent
.DESCRIPTION
    Automates the complete handover from legacy 'NGC_Telemetry_Push' and 'Daily_Plant_Backup'
    Task Scheduler jobs to the unified 'NGCTelemetryAgent'.
    Executes under NT AUTHORITY\SYSTEM or Administrator privileges without operator intervention.
#>

[CmdletBinding()]
param(
    [string]$ServerIp = "",
    [switch]$Force
)

# 1. ELEVATION CHECK
$isAdmin = ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Warning "Restarting script with Administrator privileges..."
    Start-Process powershell.exe -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`"" -Verb RunAs
    Exit
}

# 2. LOGGING SETUP
$agentDir = "C:\Hardware\NGCTelemetryAgent"
if (-not (Test-Path $agentDir)) {
    New-Item -ItemType Directory -Path $agentDir -Force | Out-Null
}
$logFile = "$agentDir\bootstrap.log"

function Write-BootstrapLog {
    param([string]$Message, [string]$Level = "INFO")
    $timestamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
    $entry = "[$timestamp] [$Level] $Message"
    Add-Content -Path $logFile -Value $entry
    switch ($Level) {
        "ERROR"   { Write-Host $entry -ForegroundColor Red }
        "WARNING" { Write-Host $entry -ForegroundColor Yellow }
        "SUCCESS" { Write-Host $entry -ForegroundColor Green }
        default   { Write-Host $entry -ForegroundColor Cyan }
    }
}

Write-BootstrapLog "======================================================="
Write-BootstrapLog "Starting Zero-Touch NGC Telemetry Agent Deployment..."

# 3. DETECT SERVER IP
if ([string]::IsNullOrWhiteSpace($ServerIp)) {
    if (Test-Path "D:\Acer-File") {
        $ServerIp = "192.168.100.243"
    } else {
        $localIp = (Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -match "^172\.16\." -and $_.IPAddress -notmatch "\.255$" } | Select-Object -First 1).IPAddress
        if ($localIp) {
            $ServerIp = $localIp -replace '\.\d+$', '.2'
        } else {
            $ServerIp = "172.16.199.2" # Fallback default (Plant 7: 172.16.197.2, Plant 8: 172.16.198.2, Plant 9: 172.16.199.2)
        }
    }
}
Write-BootstrapLog "Target NGC Dashboard Server: $ServerIp"

$apiUrl = "http://$ServerIp/api/system-status"
$updateExeUrl = "http://$ServerIp/scripts/update/NGCTelemetryAgent.exe"
$manifestUrl = "http://$ServerIp/scripts/update/agent-manifest.json"
$binaryFallbackUrl = "http://$ServerIp/scripts/NGCTelemetryAgent.exe"
$zipFallbackUrl = "http://$ServerIp/scripts/NGCTelemetryAgent.zip"
$targetExe = "$agentDir\NGCTelemetryAgent.exe"

# 3b. OPTIONAL SILENT PAWNIO DRIVER INSTALL (SKIP IF ALREADY INSTALLED)
$pawnIoInstalled = (Get-Service -Name "PawnIO" -ErrorAction SilentlyContinue) -or
                   (Test-Path "$env:SystemRoot\System32\drivers\PawnIO.sys") -or
                   (Test-Path "$env:ProgramFiles\PawnIO")

if ($pawnIoInstalled) {
    Write-BootstrapLog "PawnIO driver is already installed. Skipping download/install." "INFO"
} else {
    $pawnIoExe = "$agentDir\PawnIO_setup.exe"
    $pawnIoUrl = "http://$ServerIp/scripts/PawnIO_setup.exe"
    try {
        if (-not (Test-Path $pawnIoExe)) {
            Invoke-WebRequest -Uri $pawnIoUrl -OutFile $pawnIoExe -UseBasicParsing -TimeoutSec 10 -ErrorAction Stop
        }
        if ((Test-Path $pawnIoExe) -and (Get-Item $pawnIoExe).Length -gt 10000) {
            Write-BootstrapLog "Installing PawnIO driver silently..."
            Start-Process -FilePath $pawnIoExe -ArgumentList "-install", "-silent" -Wait -NoNewWindow -ErrorAction SilentlyContinue
        }
    } catch {
        # Optional: server may not host PawnIO_setup.exe if already installed
        Remove-Item -Path $pawnIoExe -Force -ErrorAction SilentlyContinue
    }
}

# 4. DOWNLOAD AGENT ARTIFACTS (Prefer /scripts/update/NGCTelemetryAgent.exe + SHA-256 verification)
$downloadSucceeded = $false
$expectedSha = ""

try {
    $manifestResp = Invoke-WebRequest -Uri $manifestUrl -UseBasicParsing -TimeoutSec 10 -ErrorAction Stop
    $manifestObj = $manifestResp.Content | ConvertFrom-Json
    if ($manifestObj -and $manifestObj.sha256) {
        $expectedSha = $manifestObj.sha256.ToString().Trim().ToLowerInvariant()
        Write-BootstrapLog "Found update manifest v$($manifestObj.version) (SHA-256: $expectedSha)."
    }
} catch {
    Write-BootstrapLog "Update manifest not found or unreachable; proceeding with direct binary download." "INFO"
}

$stagedExe = "$agentDir\NGCTelemetryAgent.download.exe"
Remove-Item -Path $stagedExe -Force -ErrorAction SilentlyContinue

try {
    Write-BootstrapLog "Downloading binary from $updateExeUrl..."
    Invoke-WebRequest -Uri $updateExeUrl -OutFile $stagedExe -UseBasicParsing -TimeoutSec 60 -ErrorAction Stop
    if ((Test-Path $stagedExe) -and (Get-Item $stagedExe).Length -gt 100000) {
        if (-not [string]::IsNullOrWhiteSpace($expectedSha)) {
            $actualSha = (Get-FileHash -Path $stagedExe -Algorithm SHA256).Hash.ToLowerInvariant()
            if ($actualSha -ne $expectedSha) {
                throw "SHA-256 mismatch! Expected $expectedSha, got $actualSha."
            }
            Write-BootstrapLog "SHA-256 checksum verified." "SUCCESS"
        }
        $downloadSucceeded = $true
    }
} catch {
    Remove-Item -Path $stagedExe -Force -ErrorAction SilentlyContinue
    Write-BootstrapLog "Primary download from /scripts/update/ failed: $($_.Exception.Message). Trying fallback..." "WARNING"
}

if (-not $downloadSucceeded) {
    try {
        Write-BootstrapLog "Downloading fallback binary from $binaryFallbackUrl..."
        Invoke-WebRequest -Uri $binaryFallbackUrl -OutFile $stagedExe -UseBasicParsing -TimeoutSec 60 -ErrorAction Stop
        if ((Test-Path $stagedExe) -and (Get-Item $stagedExe).Length -gt 100000) {
            $downloadSucceeded = $true
        }
    } catch {
        Remove-Item -Path $stagedExe -Force -ErrorAction SilentlyContinue
        Write-BootstrapLog "Fallback binary download failed: $($_.Exception.Message). Trying zip..." "WARNING"
    }
}

if (-not $downloadSucceeded) {
    $zipPath = "$agentDir\agent_package.zip"
    $zipExtractDir = "$agentDir\_zip_stage"
    try {
        Write-BootstrapLog "Downloading fallback package from $zipFallbackUrl..."
        Invoke-WebRequest -Uri $zipFallbackUrl -OutFile $zipPath -UseBasicParsing -TimeoutSec 60 -ErrorAction Stop
        if ((Test-Path $zipPath) -and (Get-Item $zipPath).Length -gt 10000) {
            if (Test-Path $zipExtractDir) { Remove-Item -Path $zipExtractDir -Recurse -Force -ErrorAction SilentlyContinue }
            Expand-Archive -Path $zipPath -DestinationPath $zipExtractDir -Force
            Remove-Item -Path $zipPath -Force -ErrorAction SilentlyContinue
            $extractedExe = Join-Path $zipExtractDir "NGCTelemetryAgent.exe"
            if ((Test-Path $extractedExe) -and (Get-Item $extractedExe).Length -gt 100000) {
                Move-Item -Path $extractedExe -Destination $stagedExe -Force
                $downloadSucceeded = $true
            }
            Remove-Item -Path $zipExtractDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    } catch {
        Remove-Item -Path $zipExtractDir -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item -Path $stagedExe -Force -ErrorAction SilentlyContinue
        Write-BootstrapLog "Zip fallback download failed: $($_.Exception.Message)" "ERROR"
    }
}

# 4b. STOP RUNNING AGENT ONLY AFTER DOWNLOAD & VERIFICATION SUCCEED, THEN SWAP BINARY
if (-not $downloadSucceeded -or -not (Test-Path $stagedExe)) {
    Write-BootstrapLog "Aborting bootstrap: NGCTelemetryAgent.exe download failed. Running agent & legacy tasks untouched." "ERROR"
    Exit 1
}

$runningAgent = Get-Process -Name "NGCTelemetryAgent" -ErrorAction SilentlyContinue
if ($runningAgent) {
    Write-BootstrapLog "Download complete. Stopping running NGCTelemetryAgent to apply update..." "WARNING"
    $runningAgent | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
}

Move-Item -Path $stagedExe -Destination $targetExe -Force
Write-BootstrapLog "Updated binary placed at $targetExe." "SUCCESS"

# 5. INITIALIZE DEFAULT CONFIG.JSON IF ABSENT

$configPath = "$agentDir\config.json"
if (-not (Test-Path $configPath)) {
    Write-BootstrapLog "Generating initial config.json..."
    $defaultConfig = [ordered]@{
        ServerUrl = $apiUrl
        PushIntervalSeconds = 300
        BackupScheduleTime = "18:00:00" # 6:00 PM daily
        SftpHost = "172.16.207.14"
        SftpPort = 22
        SftpUser = "svc_otsftp"
        SftpPass = "z#&A2#@VEAq&krt"
        AutoStart = $true
        StartMinimized = $true
    }
    $defaultConfig | ConvertTo-Json -Depth 5 | Set-Content -Path $configPath -Encoding UTF8
    Write-BootstrapLog "Default configuration saved." "SUCCESS"
}

# 6. REGISTER AUTO-START (TASK SCHEDULER: NGC_Telemetry_Agent as Interactive Admin)
Write-BootstrapLog "Configuring persistent Auto-Start scheduled task..."
$taskName = "NGC_Telemetry_Agent"
$currentIdentity = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
$interactiveUser = $currentIdentity
if ($interactiveUser -eq "NT AUTHORITY\SYSTEM") {
    try {
        $loggedOn = (Get-CimInstance -ClassName Win32_ComputerSystem -ErrorAction SilentlyContinue).UserName
        if (-not [string]::IsNullOrWhiteSpace($loggedOn)) {
            $interactiveUser = $loggedOn
        }
    } catch { }
}

try {
    $action = New-ScheduledTaskAction -Execute $targetExe -Argument "--minimized"
    $trigger = New-ScheduledTaskTrigger -AtLogOn
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Days 365) -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)

    if ($interactiveUser -and $interactiveUser -ne "NT AUTHORITY\SYSTEM") {
        $principal = New-ScheduledTaskPrincipal -UserId $interactiveUser -LogonType Interactive -RunLevel Highest
    } else {
        $principal = New-ScheduledTaskPrincipal -GroupId "BUILTIN\Users" -LogonType Interactive -RunLevel Highest
    }

    Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
    Write-BootstrapLog "Scheduled task '$taskName' registered successfully for '$interactiveUser'." "SUCCESS"
} catch {
    Write-BootstrapLog "Failed to register scheduled task: $($_.Exception.Message)" "WARNING"
}

# 7. LAUNCH AGENT INSTANCE (Prefer interactive session via Start-ScheduledTask if SYSTEM)
Write-BootstrapLog "Launching NGCTelemetryAgent.exe..."
$agentRunning = $false
try {
    if ($currentIdentity -eq "NT AUTHORITY\SYSTEM") {
        Start-ScheduledTask -TaskName $taskName -ErrorAction Stop
    } else {
        Start-Process -FilePath $targetExe -ArgumentList "--minimized" -ErrorAction Stop
    }
    Start-Sleep -Seconds 3

    $proc = Get-Process -Name "NGCTelemetryAgent" -ErrorAction SilentlyContinue
    if ($proc) {
        $agentRunning = $true
        Write-BootstrapLog "NGCTelemetryAgent is actively running (PID: $($proc.Id))." "SUCCESS"
    } else {
        Write-BootstrapLog "Agent process did not remain running. Legacy tasks will NOT be retired." "ERROR"
    }
} catch {
    Write-BootstrapLog "Failed to start agent: $($_.Exception.Message)" "ERROR"
}

if (-not $agentRunning) {
    Exit 1
}

# 8. RETIRE LEGACY SCHEDULED TASKS & PROCESSES (Only after new agent is confirmed running)
Write-BootstrapLog "Retiring legacy Task Scheduler jobs..."
$legacyTasks = @("NGC_Telemetry_Push", "Daily_Plant_Backup")
foreach ($task in $legacyTasks) {
    try {
        $existing = Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue
        if ($existing) {
            Disable-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue | Out-Null
            Unregister-ScheduledTask -TaskName $task -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
            Write-BootstrapLog "Successfully decommissioned legacy task: $task" "SUCCESS"
        } else {
            Write-BootstrapLog "Legacy task '$task' not found (already decommissioned)." "INFO"
        }
    } catch {
        Write-BootstrapLog "Failed to decommission task '$task': $($_.Exception.Message)" "WARNING"
    }
}

# 9. TERMINATE OBSOLETE HWINFO64 BACKGROUND PROCESS
Write-BootstrapLog "Terminating legacy HWiNFO64 processes..."
try {
    Stop-Process -Name "HWiNFO64" -Force -ErrorAction SilentlyContinue
    Write-BootstrapLog "HWiNFO64 process terminated." "INFO"
} catch {
    Write-BootstrapLog "No HWiNFO64 processes to terminate." "INFO"
}

Write-BootstrapLog "Zero-Touch Agent Deployment Completed Successfully!" "SUCCESS"
Write-BootstrapLog "======================================================="
