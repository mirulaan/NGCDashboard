# 1. DETERMINE TARGET IP ADDRESS
$ipAddress = ""
if (Test-Path "D:\Acer-File") {
    $ipAddress = "192.168.100.243"
} else {
    $localIp = (Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object IPAddress -match "^172\.16\.").IPAddress | Select-Object -First 1
    if ($localIp) {
        $ipAddress = $localIp -replace '\.\d+$', '.2'
    } else {
        Exit
    }
}

$monitorDir = "C:\Hardware\monitor"
$scriptUrl  = "http://$ipAddress/scripts/Push-Telemetry.ps1"
$localPath  = "$monitorDir\Push-Telemetry.ps1"
$tempPath   = "$monitorDir\Push-Telemetry_update.ps1"

# 1.5 ENSURE TARGET DIRECTORY EXISTS
if (-not (Test-Path $monitorDir)) {
    Write-Host "Directory $monitorDir not found. Creating it now..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $monitorDir | Out-Null
}

# 2. DOWNLOAD THE LATEST SCRIPT FROM IIS
try {
    # Download to a temp file first so we don't break the existing script if the network drops halfway
    Invoke-WebRequest -Uri $scriptUrl -OutFile $tempPath -UseBasicParsing -TimeoutSec 10
    
    # If download succeeds, overwrite the old script
    Move-Item -Path $tempPath -Destination $localPath -Force
} catch {
    Write-Host "Could not reach server for updates. Using cached local script." -ForegroundColor Yellow
}

# 3. EXECUTE THE SCRIPT
if (Test-Path $localPath) {
    # Launch the script as a hidden background process and wait for it to finish
    Start-Process powershell.exe -ArgumentList "-WindowStyle Hidden -NoProfile -ExecutionPolicy Bypass -File `"$localPath`"" -Wait
}