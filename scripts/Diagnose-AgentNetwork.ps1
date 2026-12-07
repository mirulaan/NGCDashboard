<#
.SYNOPSIS
    Network & HTTP Diagnostic Script for NGC Telemetry Edge PCs
.DESCRIPTION
    Diagnoses why an edge PC can ping the Plant Server (172.16.x.2) but fails HTTP/browser downloads
    (e.g. ERR_CONNECTION_RESET, proxy interference, firewall, ARP/IP conflict, or IIS binding issues).
    Saves a full report to C:\Hardware\network_diag_<timestamp>.txt.
#>

[CmdletBinding()]
param(
    [string]$ServerIp = ""
)

$ErrorActionPreference = "Continue"
$timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$outDir = "C:\Hardware"
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }
$reportPath = Join-Path $outDir "network_diag_$timestamp.txt"

$sb = [System.Text.StringBuilder]::new()
function Log-Line {
    param([string]$Text = "", [string]$Color = "White")
    Write-Host $Text -ForegroundColor $Color
    [void]$sb.AppendLine($Text)
}

Log-Line "================================================================" "Cyan"
Log-Line "  NGC Edge PC Network & HTTP Diagnostic Report" "Cyan"
Log-Line "  Generated: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')" "Cyan"
Log-Line "  Hostname:  $env:COMPUTERNAME" "Cyan"
Log-Line "================================================================" "Cyan"

# 1. Detect Local 172.16.x.x IP and Target Server IP
$local172Ips = @(Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
    Where-Object { $_.IPAddress -match "^172\.16\." -and $_.IPAddress -notmatch "\.255$" })

$primaryIp = ($local172Ips | Select-Object -First 1).IPAddress
if ([string]::IsNullOrWhiteSpace($ServerIp)) {
    if ($primaryIp) {
        $ServerIp = $primaryIp -replace '\.\d+$', '.2'
    } else {
        $ServerIp = "172.16.198.2"
    }
}

Log-Line "`n[1] NETWORK INTERFACES & ROUTING" "Yellow"
Log-Line "Detected Edge 172.16 IP: $primaryIp"
Log-Line "Target Server IP:        $ServerIp"
Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
    Where-Object { $_.IPAddress -ne "127.0.0.1" } |
    ForEach-Object {
        Log-Line ("  - {0,-28} IP: {1,-16} Prefix: /{2}" -f $_.InterfaceAlias, $_.IPAddress, $_.PrefixLength)
    }

Log-Line "`nRoute to $ServerIp :"
try {
    $route = Find-NetRoute -RemoteIPAddress $ServerIp -ErrorAction Stop
    $route | ForEach-Object {
        Log-Line ("  Interface: {0} | NextHop: {1} | Prefix: {2}" -f $_.InterfaceAlias, $_.NextHop, $_.DestinationPrefix)
    }
} catch {
    Log-Line "  Find-NetRoute failed: $($_.Exception.Message)" "Red"
}

# 2. ARP Check (Detects IP Conflict / Spoofing)
Log-Line "`n[2] ARP ENTRY FOR $ServerIp (Check MAC Address Consistency)" "Yellow"
$pingOut = ping -n 2 $ServerIp | Out-String
Log-Line $pingOut.Trim()
$arpOut = arp -a $ServerIp | Out-String
Log-Line $arpOut.Trim()

# 3. Traceroute (Verify Direct vs Routed Hop)
Log-Line "`n[3] TRACEROUTE TO $ServerIp" "Yellow"
$traceOut = tracert -d -h 5 -w 1000 $ServerIp | Out-String
Log-Line $traceOut.Trim()

# 4. Raw TCP Socket Port Tests
Log-Line "`n[4] RAW TCP PORT CONNECTIVITY TESTS" "Yellow"
foreach ($port in @(80, 443, 8000, 445)) {
    $tcp = New-Object System.Net.Sockets.TcpClient
    try {
        $ar = $tcp.BeginConnect($ServerIp, $port, $null, $null)
        $ok = $ar.AsyncWaitHandle.WaitOne(3000, $false)
        if ($ok -and $tcp.Connected) {
            $tcp.EndConnect($ar)
            Log-Line ("  TCP {0}:{1,-5} -> CONNECTED" -f $ServerIp, $port) "Green"
        } elseif (-not $ok) {
            Log-Line ("  TCP {0}:{1,-5} -> TIMEOUT (3s)" -f $ServerIp, $port) "Red"
        } else {
            $tcp.EndConnect($ar)
        }
    } catch {
        $inner = $_.Exception.InnerException
        $sockErr = if ($inner -is [System.Net.Sockets.SocketException]) { $inner.SocketErrorCode } else { $_.Exception.Message }
        Log-Line ("  TCP {0}:{1,-5} -> FAILED ({2})" -f $ServerIp, $port, $sockErr) "Red"
    } finally {
        $tcp.Close()
    }
}

# 5. Windows Proxy / WinHTTP / Environment Proxy Check
Log-Line "`n[5] WINDOWS PROXY & WINHTTP SETTINGS" "Yellow"
try {
    $ie = Get-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings" -ErrorAction SilentlyContinue
    Log-Line "  IE/Edge ProxyEnable:  $($ie.ProxyEnable)"
    Log-Line "  IE/Edge ProxyServer:  $($ie.ProxyServer)"
    Log-Line "  IE/Edge ProxyOverride:$($ie.ProxyOverride)"
    Log-Line "  IE/Edge AutoConfigURL:$($ie.AutoConfigURL)"
} catch { }
$winhttp = netsh winhttp show proxy | Out-String
Log-Line "  WinHTTP Proxy:`n$($winhttp.Trim())"
Log-Line "  Env HTTP_PROXY:  $env:HTTP_PROXY"
Log-Line "  Env HTTPS_PROXY: $env:HTTPS_PROXY"

# 6. HTTP Tests (With System Proxy vs Direct Bypassing Proxy)
Log-Line "`n[6] HTTP TESTS TO $ServerIp" "Yellow"
$testUrls = @(
    "http://$ServerIp/api/agent/version",
    "http://$ServerIp/scripts/update/agent-manifest.json",
    "http://$ServerIp/scripts/update/NGCTelemetryAgent.exe"
)

foreach ($url in $testUrls) {
    foreach ($mode in @("Direct (No Proxy)", "System Proxy")) {
        try {
            $req = [System.Net.HttpWebRequest]::Create($url)
            $req.Method = if ($url -like "*.exe") { "HEAD" } else { "GET" }
            $req.Timeout = 5000
            if ($mode -eq "Direct (No Proxy)") {
                $req.Proxy = $null
            }
            $resp = $req.GetResponse()
            $code = [int]$resp.StatusCode
            $len = $resp.ContentLength
            $resp.Close()
            Log-Line ("  [{0,-17}] {1} -> HTTP {2} (Length: {3})" -f $mode, $url, $code, $len) "Green"
        } catch [System.Net.WebException] {
            $status = $_.Exception.Status
            $httpCode = if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { "None" }
            $innerMsg = if ($_.Exception.InnerException) { $_.Exception.InnerException.Message } else { $_.Exception.Message }
            Log-Line ("  [{0,-17}] {1} -> FAILED (Status: {2}, HTTP: {3}, Detail: {4})" -f $mode, $url, $status, $httpCode, $innerMsg) "Red"
        } catch {
            Log-Line ("  [{0,-17}] {1} -> ERROR ({2})" -f $mode, $url, $_.Exception.Message) "Red"
        }
    }
}

# 7. Local Firewall & Security Software
Log-Line "`n[7] LOCAL FIREWALL & ANTIVIRUS" "Yellow"
try {
    Get-NetFirewallProfile -ErrorAction SilentlyContinue | ForEach-Object {
        Log-Line ("  Firewall {0,-10}: Enabled={1}, DefaultOutbound={2}" -f $_.Name, $_.Enabled, $_.DefaultOutboundAction)
    }
} catch { }

try {
    $av = Get-CimInstance -Namespace "root\SecurityCenter2" -ClassName AntiVirusProduct -ErrorAction SilentlyContinue
    foreach ($item in $av) {
        Log-Line "  Security Product: $($item.displayName)"
    }
} catch { }

Set-Content -Path $reportPath -Value $sb.ToString() -Encoding UTF8
Log-Line "`n================================================================" "Cyan"
Log-Line "Report saved to: $reportPath" "Green"
Log-Line "================================================================" "Cyan"
