using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using NGCTelemetryAgent.Models;

namespace NGCTelemetryAgent.Services;

public class AgentUpdateService
{
    private const int MaxRetriesPerNonce = 3;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly AgentConfig _config;
    private readonly DailyBackupService _backupService;
    private readonly Action<string>? _logger;
    private readonly HttpClient _httpClient = new(new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(10)
    }) { Timeout = TimeSpan.FromMinutes(3) };
    private readonly string _updatesDir;
    private readonly string _statePath;
    private readonly SemaphoreSlim _updateLock = new(1, 1);
    private readonly bool _launchMinimized;

    public Func<Task>? RequestShutdownForUpdateAsync { get; set; }

    public AgentUpdateService(
        AgentConfig config,
        DailyBackupService backupService,
        bool launchMinimized,
        Action<string>? logger = null)
    {
        _config = config;
        _backupService = backupService;
        _launchMinimized = launchMinimized;
        _logger = logger;
        _updatesDir = Path.Combine(AppContext.BaseDirectory, "updates");
        _statePath = Path.Combine(AppContext.BaseDirectory, "update_state.json");
    }

    private void Log(string msg, string level = "INFO") =>
        _logger?.Invoke($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] [Updater] {msg}");

    public void CleanupAfterUpdate()
    {
        try
        {
            var currentExe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(currentExe))
            {
                var bakPath = currentExe + ".bak";
                if (File.Exists(bakPath))
                {
                    File.Delete(bakPath);
                    Log("Cleaned up previous .bak binary after successful update.", "SUCCESS");
                }
            }

            if (Directory.Exists(_updatesDir))
            {
                Directory.Delete(_updatesDir, recursive: true);
            }

            var state = LoadState();
            if (!string.IsNullOrEmpty(state.PendingNonce))
            {
                state.LastAppliedNonce = state.PendingNonce;
                state.PendingNonce = null;
                state.FailedNonce = null;
                state.RetryCount = 0;
                state.LastUpdatedAt = DateTime.Now.ToString("O");
                SaveState(state);
                Log($"Confirmed update nonce '{state.LastAppliedNonce}' applied.", "SUCCESS");
            }
        }
        catch { }
    }

    public async Task<UpdateInfo?> CheckForUpdatesAsync(string plant, string line, string side, CancellationToken ct = default)
    {
        var baseUrl = ConfigService.GetServerBaseUrl(_config.ServerUrl);
        var currentVer = AgentInfo.CurrentAssemblyVersion;
        var url = $"{baseUrl}/api/agent/version?plant={Uri.EscapeDataString(plant)}&line={Uri.EscapeDataString(line)}&side={Uri.EscapeDataString(side)}&current_version={Uri.EscapeDataString(currentVer)}";

        var response = await _httpClient.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize<UpdateInfo>(json);
    }

    public bool ShouldSkipForceNonce(string? nonce)
    {
        if (string.IsNullOrWhiteSpace(nonce)) return true;
        var state = LoadState();

        if (string.Equals(state.LastAppliedNonce, nonce, StringComparison.OrdinalIgnoreCase))
            return true;

        if (string.Equals(state.FailedNonce, nonce, StringComparison.OrdinalIgnoreCase) && state.RetryCount >= MaxRetriesPerNonce)
            return true;

        return false;
    }

    public async Task<bool> InstallUpdateAsync(
        UpdateInfo info,
        IProgress<double>? progress = null,
        Action<string>? statusCallback = null,
        CancellationToken ct = default)
    {
        if (!await _updateLock.WaitAsync(0, ct))
        {
            Log("Update installation already in progress.", "WARNING");
            return false;
        }

        string? nonce = info.ForceUpdate ? info.ForceNonce : null;

        try
        {
            // 1. Defer while DailyBackupService is actively running
            while (_backupService.IsRunning)
            {
                statusCallback?.Invoke("Waiting for active daily backup to finish...");
                Log("Deferring software update until active daily backup completes...");
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }

            Directory.CreateDirectory(_updatesDir);
            var stagedExe = Path.Combine(_updatesDir, "NGCTelemetryAgent.new.exe");
            if (File.Exists(stagedExe)) File.Delete(stagedExe);

            var baseUrl = ConfigService.GetServerBaseUrl(_config.ServerUrl);
            var downloadUrl = info.DownloadUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? info.DownloadUrl
                : $"{baseUrl}/{info.DownloadUrl.TrimStart('/')}";

            statusCallback?.Invoke($"Downloading v{info.LatestVersion}...");
            Log($"Downloading update v{info.LatestVersion} from {downloadUrl}...");

            // 2. Download with progress
            using (var resp = await _httpClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                var totalBytes = resp.Content.Headers.ContentLength ?? info.SizeBytes ?? -1L;

                await using var contentStream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fileStream = new FileStream(stagedExe, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

                var buffer = new byte[81920];
                long totalRead = 0;
                int bytesRead;
                while ((bytesRead = await contentStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                    totalRead += bytesRead;
                    if (totalBytes > 0)
                    {
                        progress?.Report(Math.Clamp((double)totalRead / totalBytes * 100.0, 0, 100));
                    }
                }
            }

            var fileInfo = new FileInfo(stagedExe);
            if (!fileInfo.Exists || fileInfo.Length == 0)
            {
                throw new InvalidOperationException("Downloaded update binary is empty.");
            }

            // 3. SHA-256 verification
            if (!string.IsNullOrWhiteSpace(info.Sha256))
            {
                statusCallback?.Invoke("Verifying SHA-256 checksum...");
                using var sha = SHA256.Create();
                await using var fs = File.OpenRead(stagedExe);
                var hashBytes = await sha.ComputeHashAsync(fs, ct);
                var actualSha = Convert.ToHexString(hashBytes).ToLowerInvariant();
                var expectedSha = info.Sha256.Trim().ToLowerInvariant();

                if (!string.Equals(actualSha, expectedSha, StringComparison.Ordinal))
                {
                    File.Delete(stagedExe);
                    throw new InvalidOperationException($"SHA-256 mismatch! Expected {expectedSha}, got {actualSha}.");
                }
                Log("SHA-256 checksum verified.", "SUCCESS");
            }

            var currentExe = Environment.ProcessPath
                ?? throw new InvalidOperationException("Cannot determine current executable path.");

            // Record pending nonce before swap
            if (!string.IsNullOrWhiteSpace(nonce))
            {
                var state = LoadState();
                state.PendingNonce = nonce;
                SaveState(state);
            }

            // 4. Write detached swapper script
            statusCallback?.Invoke("Applying update and restarting...");
            var cmdPath = Path.Combine(_updatesDir, "apply_update.cmd");
            var pid = Environment.ProcessId;
            var relaunchArgs = (_launchMinimized || _config.StartMinimized) ? "--minimized" : "";

            var cmdContent = $@"@echo off
setlocal
set ""OLD_PID={pid}""
set ""CUR_EXE={currentExe}""
set ""BAK_EXE={currentExe}.bak""
set ""NEW_EXE={stagedExe}""
set ""RELAUNCH_ARGS={relaunchArgs}""

:waitloop
tasklist /FI ""PID eq %OLD_PID%"" 2>NUL | find /I /N ""%OLD_PID%"">NUL
if ""%ERRORLEVEL%""==""0"" (
    timeout /t 1 /nobreak >NUL
    goto waitloop
)

if exist ""%BAK_EXE%"" del /F /Q ""%BAK_EXE%""
move /Y ""%CUR_EXE%"" ""%BAK_EXE%"" >NUL
if errorlevel 1 exit /b 1

move /Y ""%NEW_EXE%"" ""%CUR_EXE%"" >NUL
if errorlevel 1 (
    move /Y ""%BAK_EXE%"" ""%CUR_EXE%"" >NUL
    start """" ""%CUR_EXE%"" %RELAUNCH_ARGS%
    exit /b 1
)

start """" ""%CUR_EXE%"" %RELAUNCH_ARGS%
if errorlevel 1 (
    del /F /Q ""%CUR_EXE%"" >NUL
    move /Y ""%BAK_EXE%"" ""%CUR_EXE%"" >NUL
    start """" ""%CUR_EXE%"" %RELAUNCH_ARGS%
    exit /b 1
)
exit /b 0
";
            await File.WriteAllTextAsync(cmdPath, cmdContent, ct);

            Log("Launching detached update swapper and shutting down current agent...", "SUCCESS");

            Process.Start(new ProcessStartInfo("cmd.exe", $"/C \"{cmdPath}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = _updatesDir
            });

            if (RequestShutdownForUpdateAsync != null)
            {
                await RequestShutdownForUpdateAsync();
            }

            return true;
        }
        catch (Exception ex)
        {
            Log($"Update installation failed: {ex.Message}", "ERROR");
            statusCallback?.Invoke($"Update failed: {ex.Message}");

            if (!string.IsNullOrWhiteSpace(nonce))
            {
                var state = LoadState();
                state.PendingNonce = null;
                if (string.Equals(state.FailedNonce, nonce, StringComparison.OrdinalIgnoreCase))
                    state.RetryCount++;
                else
                {
                    state.FailedNonce = nonce;
                    state.RetryCount = 1;
                }
                state.LastUpdatedAt = DateTime.Now.ToString("O");
                SaveState(state);
            }

            return false;
        }
        finally
        {
            _updateLock.Release();
        }
    }

    private UpdateState LoadState()
    {
        try
        {
            if (File.Exists(_statePath))
            {
                var json = File.ReadAllText(_statePath);
                return JsonSerializer.Deserialize<UpdateState>(json) ?? new UpdateState();
            }
        }
        catch { }
        return new UpdateState();
    }

    private void SaveState(UpdateState state)
    {
        try
        {
            File.WriteAllText(_statePath, JsonSerializer.Serialize(state, JsonOptions));
        }
        catch { }
    }
}
