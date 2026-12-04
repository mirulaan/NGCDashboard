using System.Net.Http;
using System.Text;
using System.Text.Json;
using NGCTelemetryAgent.Models;

namespace NGCTelemetryAgent.Services;

public class TelemetryDispatcherService
{
    private readonly AgentConfig _config;
    private readonly TelemetryCollectorService _collector;
    private readonly DailyBackupService _backupService;
    private readonly Action<string>? _logger;
    private readonly HttpClient _httpClient;
    private readonly CancellationTokenSource _cts = new();

    public DateTime? LastSuccessfulPush { get; private set; }
    public string? LastPushError { get; private set; }

    public event Action<UpdateInfo>? UpdatePolicyReceived;
    public event Action? TelemetryPushed;

    public TelemetryDispatcherService(
        AgentConfig config,
        TelemetryCollectorService collector,
        DailyBackupService backupService,
        Action<string>? logger = null)
    {
        _config = config;
        _collector = collector;
        _backupService = backupService;
        _logger = logger;
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(10)
        };
        _httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        _httpClient.DefaultRequestHeaders.ExpectContinue = false;
        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    private void Log(string message, string level = "INFO")
    {
        var msg = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] [Dispatcher] {message}";
        _logger?.Invoke(msg);
    }

    public void Start()
    {
        Task.Run(async () => await DispatchLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        _cts.Cancel();
    }

    public async Task<bool> PushNowAsync()
    {
        try
        {
            var payload = _collector.Collect(_backupService.CurrentStatus);
            Log($"Dispatching telemetry packet to {_config.ServerUrl} (Plant: {payload.Plant}, Line: {payload.Line}-{payload.Tier1}, v{payload.Agent.Version})...");

            var jsonPayload = JsonSerializer.Serialize(payload);
            using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            var response = await _httpClient.PostAsync(_config.ServerUrl, content);

            if (response.IsSuccessStatusCode)
            {
                LastSuccessfulPush = DateTime.Now;
                LastPushError = null;
                Log($"Server accepted telemetry (HTTP {(int)response.StatusCode}).", "SUCCESS");

                try
                {
                    var body = await response.Content.ReadAsStringAsync();
                    if (!string.IsNullOrWhiteSpace(body))
                    {
                        using var doc = JsonDocument.Parse(body);
                        if (doc.RootElement.TryGetProperty("update", out var updateEl))
                        {
                            var updateInfo = JsonSerializer.Deserialize<UpdateInfo>(updateEl.GetRawText());
                            if (updateInfo != null)
                            {
                                UpdatePolicyReceived?.Invoke(updateInfo);
                            }
                        }
                    }
                }
                catch { }

                TelemetryPushed?.Invoke();
                return true;
            }
            else
            {
                LastPushError = $"HTTP {(int)response.StatusCode}: {response.ReasonPhrase}";
                Log($"Server rejected payload: {LastPushError}", "WARNING");
                TelemetryPushed?.Invoke();
                return false;
            }
        }
        catch (Exception ex)
        {
            var detail = ex.InnerException != null ? $" ({ex.InnerException.Message})" : "";
            LastPushError = ex switch
            {
                TaskCanceledException or TimeoutException => $"Connection timeout reaching server {_config.ServerUrl}{detail}",
                HttpRequestException => $"Unable to connect to dashboard server ({ex.Message}{detail})",
                _ => $"{ex.Message}{detail}"
            };
            Log($"Failed to push telemetry: {LastPushError}", "ERROR");
            TelemetryPushed?.Invoke();
            return false;
        }
    }

    private async Task DispatchLoopAsync(CancellationToken token)
    {
        Log("Telemetry dispatch loop started.");
        await PushNowAsync();

        while (!token.IsCancellationRequested)
        {
            try
            {
                var delaySeconds = Math.Max(30, _config.PushIntervalSeconds);
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), token);

                if (!token.IsCancellationRequested)
                {
                    await PushNowAsync();
                }
            }
            catch (TaskCanceledException) { break; }
            catch (Exception ex)
            {
                Log($"Error in dispatch loop: {ex.Message}", "ERROR");
            }
        }

        Log("Telemetry dispatch loop stopped.");
    }
}
