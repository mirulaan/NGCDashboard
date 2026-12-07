using System.Reflection;
using System.Text.Json.Serialization;

namespace NGCTelemetryAgent.Models;

public class TelemetryPayload
{
    [JsonPropertyName("Plant")]
    public string Plant { get; set; } = "";

    [JsonPropertyName("Line")]
    public string Line { get; set; } = "";

    [JsonPropertyName("Tier 1")]
    public string Tier1 { get; set; } = "";

    [JsonPropertyName("Tier 2")]
    public string Tier2 { get; set; } = "";

    [JsonPropertyName("IpAddress")]
    public string IpAddress { get; set; } = "";

    [JsonPropertyName("Agent")]
    public AgentInfo Agent { get; set; } = new();

    [JsonPropertyName("Backup_Status")]
    public BackupStatus? BackupStatus { get; set; }

    [JsonPropertyName("Version")]
    public Dictionary<string, string> Version { get; set; } = new();

    [JsonPropertyName("Config Model")]
    public Dictionary<string, string> ConfigModel { get; set; } = new();

    [JsonPropertyName("SSD_Status")]
    public List<SsdStatus> SsdStatus { get; set; } = new();

    [JsonPropertyName("PC Thermal")]
    public Dictionary<string, string> PcThermal { get; set; } = new();

    [JsonPropertyName("Network_Devices")]
    public List<NetworkDeviceStatus> NetworkDevices { get; set; } = new();

    [JsonPropertyName("Infra_Health")]
    public InfraHealthStatus? InfraHealth { get; set; }
}

public class AgentInfo
{
    public static string CurrentAssemblyVersion
    {
        get
        {
            var infoVer = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                .InformationalVersion;
            if (!string.IsNullOrWhiteSpace(infoVer))
            {
                var plusIdx = infoVer.IndexOf('+');
                return plusIdx > 0 ? infoVer[..plusIdx] : infoVer;
            }
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v != null ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.2";
        }
    }

    [JsonPropertyName("Version")]
    public string Version { get; set; } = CurrentAssemblyVersion;

    [JsonPropertyName("UptimeSeconds")]
    public long UptimeSeconds { get; set; }

    [JsonPropertyName("PushIntervalSeconds")]
    public int PushIntervalSeconds { get; set; } = 300;
}

public class SsdStatus
{
    [JsonPropertyName("DiskModel")]
    public string DiskModel { get; set; } = "Drive";

    [JsonPropertyName("PhysicalDiskNumber")]
    public int PhysicalDiskNumber { get; set; }

    [JsonPropertyName("DriveLetter")]
    public string DriveLetter { get; set; } = "C:";

    [JsonPropertyName("TotalSpaceGB")]
    public double TotalSpaceGB { get; set; }

    [JsonPropertyName("RemainingSpaceGB")]
    public double RemainingSpaceGB { get; set; }

    [JsonPropertyName("TemperatureCelsius")]
    public int TemperatureCelsius { get; set; } = 35;

    [JsonPropertyName("PercentageUsed")]
    public int PercentageUsed { get; set; }

    [JsonPropertyName("CriticalWarning")]
    public int? CriticalWarning { get; set; }

    [JsonPropertyName("MediaErrors")]
    public long? MediaErrors { get; set; }

    [JsonPropertyName("ErrorLogEntries")]
    public long? ErrorLogEntries { get; set; }

    [JsonPropertyName("UnsafeShutdowns")]
    public long? UnsafeShutdowns { get; set; }

    [JsonPropertyName("WarningTempTime")]
    public long? WarningTempTime { get; set; }

    [JsonPropertyName("CriticalTempTime")]
    public long? CriticalTempTime { get; set; }

    [JsonPropertyName("AvailableSpare")]
    public int? AvailableSpare { get; set; }

    [JsonPropertyName("AvailableSparePercent")]
    public int AvailableSparePercent { get; set; } = 100;

    [JsonPropertyName("ReallocatedSectors")]
    public int ReallocatedSectors { get; set; } = 0;

    [JsonPropertyName("PendingSectors")]
    public int PendingSectors { get; set; } = 0;

    [JsonPropertyName("UncorrectableErrors")]
    public int UncorrectableErrors { get; set; } = 0;

    [JsonPropertyName("HealthStatus")]
    public string HealthStatus { get; set; } = "PASSED";
}

public class NetworkDeviceStatus
{
    [JsonPropertyName("Interface")]
    public string Interface { get; set; } = "";

    [JsonPropertyName("Group")]
    public string Group { get; set; } = "";

    [JsonPropertyName("Name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("Ip")]
    public string Ip { get; set; } = "";

    [JsonPropertyName("Online")]
    public bool Online { get; set; }
}

public class InfraHealthStatus
{
    [JsonPropertyName("Status")]
    public string Status { get; set; } = "HEALTHY"; // HEALTHY, DEGRADED, CRITICAL

    [JsonPropertyName("StatusReason")]
    public string StatusReason { get; set; } = "All links nominal";

    [JsonPropertyName("AdapterName")]
    public string AdapterName { get; set; } = "";

    [JsonPropertyName("LinkSpeed")]
    public string LinkSpeed { get; set; } = "-";

    [JsonPropertyName("LinkSpeedMbps")]
    public long LinkSpeedMbps { get; set; }

    [JsonPropertyName("RxErrors")]
    public long RxErrors { get; set; }

    [JsonPropertyName("TxErrors")]
    public long TxErrors { get; set; }

    [JsonPropertyName("RxDiscards")]
    public long RxDiscards { get; set; }

    [JsonPropertyName("TxDiscards")]
    public long TxDiscards { get; set; }

    [JsonPropertyName("GatewayIp")]
    public string GatewayIp { get; set; } = "";

    [JsonPropertyName("GatewayReachable")]
    public bool GatewayReachable { get; set; }

    [JsonPropertyName("GatewayPingMs")]
    public long? GatewayPingMs { get; set; }

    [JsonPropertyName("ServerIp")]
    public string ServerIp { get; set; } = "";

    [JsonPropertyName("ServerPingMs")]
    public long? ServerPingMs { get; set; }

    [JsonPropertyName("ServerHttpStatus")]
    public int? ServerHttpStatus { get; set; }

    [JsonPropertyName("ServerHttpLatencyMs")]
    public long? ServerHttpLatencyMs { get; set; }

    [JsonPropertyName("Adapters")]
    public List<NetworkAdapterHealth> Adapters { get; set; } = new();
}

public class NetworkAdapterHealth
{
    [JsonPropertyName("Name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("Ip")]
    public string Ip { get; set; } = "";

    [JsonPropertyName("LinkSpeed")]
    public string LinkSpeed { get; set; } = "-";

    [JsonPropertyName("LinkSpeedMbps")]
    public long LinkSpeedMbps { get; set; }

    [JsonPropertyName("RxErrors")]
    public long RxErrors { get; set; }

    [JsonPropertyName("TxErrors")]
    public long TxErrors { get; set; }

    [JsonPropertyName("Discards")]
    public long Discards { get; set; }

    [JsonPropertyName("Status")]
    public string Status { get; set; } = "HEALTHY";
}
