using System.Diagnostics;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using NGCTelemetryAgent.Models;

namespace NGCTelemetryAgent.Services;

public sealed class InfraHealthService
{
    private static readonly HttpClient ProbeHttpClient = new(new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(3)
    })
    {
        Timeout = TimeSpan.FromSeconds(4)
    };

    public async Task<InfraHealthStatus> CheckAsync(string serverUrl)
    {
        var result = new InfraHealthStatus();

        string primaryAdapterName = "";
        string primaryLinkSpeed = "-";
        long primarySpeedMbps = 0;
        long primaryRxErr = 0, primaryTxErr = 0, primaryRxDisc = 0, primaryTxDisc = 0;
        string gatewayIp = "";
        bool primaryFound = false;

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                var ipProps = ni.GetIPProperties();
                var ipv4 = ipProps.UnicastAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork &&
                                         !a.Address.ToString().StartsWith("169.254."));

                if (ipv4 == null) continue;

                var ipStr = ipv4.Address.ToString();
                long speedMbps = ni.Speed > 0 ? ni.Speed / 1_000_000 : 0;
                string speedLabel = FormatLinkSpeed(ni.Speed);

                long rxErr = 0, txErr = 0, rxDisc = 0, txDisc = 0;
                try
                {
                    var stats = ni.GetIPStatistics();
                    rxErr = stats.IncomingPacketsWithErrors;
                    txErr = stats.OutgoingPacketsWithErrors;
                    rxDisc = stats.IncomingPacketsDiscarded;
                    txDisc = stats.OutgoingPacketsDiscarded;
                }
                catch { }

                bool is172 = ipStr.StartsWith("172.16.");
                string adapterStatus = "HEALTHY";
                if (is172 && speedMbps > 0 && speedMbps < 1000)
                    adapterStatus = "DEGRADED";
                else if (rxErr + txErr > 0)
                    adapterStatus = "DEGRADED";

                result.Adapters.Add(new NetworkAdapterHealth
                {
                    Name = ni.Name,
                    Ip = ipStr,
                    LinkSpeed = speedLabel,
                    LinkSpeedMbps = speedMbps,
                    RxErrors = rxErr,
                    TxErrors = txErr,
                    Discards = rxDisc + txDisc,
                    Status = adapterStatus
                });

                if (is172 && !primaryFound)
                {
                    primaryFound = true;
                    primaryAdapterName = ni.Name;
                    primaryLinkSpeed = speedLabel;
                    primarySpeedMbps = speedMbps;
                    primaryRxErr = rxErr;
                    primaryTxErr = txErr;
                    primaryRxDisc = rxDisc;
                    primaryTxDisc = txDisc;

                    var gw = ipProps.GatewayAddresses
                        .FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork);
                    if (gw != null)
                        gatewayIp = gw.Address.ToString();
                }
            }
        }
        catch { }

        result.AdapterName = primaryAdapterName;
        result.LinkSpeed = primaryLinkSpeed;
        result.LinkSpeedMbps = primarySpeedMbps;
        result.RxErrors = primaryRxErr;
        result.TxErrors = primaryTxErr;
        result.RxDiscards = primaryRxDisc;
        result.TxDiscards = primaryTxDisc;
        result.GatewayIp = gatewayIp;

        // Resolve Server IP from ServerUrl
        string serverHost = "";
        string baseUrl = ConfigService.GetServerBaseUrl(serverUrl);
        if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
        {
            serverHost = uri.Host;
        }
        result.ServerIp = serverHost;

        // Parallel Gateway Ping + Server Ping + Server HTTP HEAD probe
        var gwPingTask = !string.IsNullOrWhiteSpace(gatewayIp) ? PingOnceAsync(gatewayIp) : Task.FromResult<(bool, long?)>((false, null));
        var srvPingTask = !string.IsNullOrWhiteSpace(serverHost) ? PingOnceAsync(serverHost) : Task.FromResult<(bool, long?)>((false, null));
        var httpTask = !string.IsNullOrWhiteSpace(baseUrl) ? ProbeHttpAsync($"{baseUrl}/api/agent/version") : Task.FromResult<(int?, long?)>((null, null));

        await Task.WhenAll(gwPingTask, srvPingTask, httpTask);

        var (gwOk, gwMs) = gwPingTask.Result;
        result.GatewayReachable = gwOk;
        result.GatewayPingMs = gwMs;

        var (_, srvMs) = srvPingTask.Result;
        result.ServerPingMs = srvMs;

        var (httpCode, httpMs) = httpTask.Result;
        result.ServerHttpStatus = httpCode;
        result.ServerHttpLatencyMs = httpMs;

        // Evaluate overall Infra Health
        var reasons = new List<string>();
        if (!primaryFound)
        {
            result.Status = "CRITICAL";
            reasons.Add("Primary 172.16.x.x NIC down/missing");
        }
        else if (httpCode == null || httpCode >= 500)
        {
            result.Status = "CRITICAL";
            reasons.Add("Server HTTP unreachable");
        }
        else
        {
            bool degraded = false;
            if (primarySpeedMbps > 0 && primarySpeedMbps < 1000)
            {
                degraded = true;
                reasons.Add($"Degraded uplink ({primaryLinkSpeed})");
            }
            if (primaryRxErr + primaryTxErr > 0)
            {
                degraded = true;
                reasons.Add($"Packet errors (Rx:{primaryRxErr}, Tx:{primaryTxErr})");
            }
            if (srvMs.HasValue && srvMs.Value > 50)
            {
                degraded = true;
                reasons.Add($"High server latency ({srvMs}ms)");
            }

            result.Status = degraded ? "DEGRADED" : "HEALTHY";
            if (!degraded)
            {
                reasons.Add($"All links nominal ({primaryLinkSpeed})");
            }
        }

        result.StatusReason = string.Join(" • ", reasons);
        return result;
    }

    private static async Task<(bool Ok, long? Ms)> PingOnceAsync(string ip)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(ip, 1000);
            if (reply.Status == IPStatus.Success)
                return (true, reply.RoundtripTime);
        }
        catch { }
        return (false, null);
    }

    private static async Task<(int? StatusCode, long? LatencyMs)> ProbeHttpAsync(string url)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, url);
            using var resp = await ProbeHttpClient.SendAsync(req);
            sw.Stop();
            return ((int)resp.StatusCode, sw.ElapsedMilliseconds);
        }
        catch
        {
            return (null, null);
        }
    }

    private static string FormatLinkSpeed(long bitsPerSecond)
    {
        if (bitsPerSecond <= 0) return "-";
        if (bitsPerSecond >= 1_000_000_000)
            return $"{bitsPerSecond / 1_000_000_000.0:0.#} Gbps";
        return $"{bitsPerSecond / 1_000_000.0:0.#} Mbps";
    }
}
