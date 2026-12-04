using System.Text.Json.Serialization;

namespace NGCTelemetryAgent.Models;

public class UpdateInfo
{
    [JsonPropertyName("latest_version")]
    public string LatestVersion { get; set; } = string.Empty;

    [JsonPropertyName("current_version")]
    public string? CurrentVersion { get; set; }

    [JsonPropertyName("update_available")]
    public bool UpdateAvailable { get; set; }

    [JsonPropertyName("force_update")]
    public bool ForceUpdate { get; set; }

    [JsonPropertyName("force_nonce")]
    public string? ForceNonce { get; set; }

    [JsonPropertyName("policy_scope")]
    public string PolicyScope { get; set; } = "none";

    [JsonPropertyName("download_url")]
    public string DownloadUrl { get; set; } = "/scripts/update/NGCTelemetryAgent.exe";

    [JsonPropertyName("sha256")]
    public string? Sha256 { get; set; }

    [JsonPropertyName("size_bytes")]
    public long? SizeBytes { get; set; }

    [JsonPropertyName("built_at")]
    public string? BuiltAt { get; set; }
}

public class UpdateState
{
    [JsonPropertyName("last_applied_nonce")]
    public string? LastAppliedNonce { get; set; }

    [JsonPropertyName("pending_nonce")]
    public string? PendingNonce { get; set; }

    [JsonPropertyName("failed_nonce")]
    public string? FailedNonce { get; set; }

    [JsonPropertyName("retry_count")]
    public int RetryCount { get; set; }

    [JsonPropertyName("last_updated_at")]
    public string? LastUpdatedAt { get; set; }
}
