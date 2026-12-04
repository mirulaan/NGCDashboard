using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using NGCTelemetryAgent.Models;

namespace NGCTelemetryAgent.Services;

public class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _configPath;

    public ConfigService()
    {
        _configPath = Path.Combine(AppContext.BaseDirectory, "config.json");
    }

    public AgentConfig LoadOrCreate()
    {
        if (File.Exists(_configPath))
        {
            try
            {
                var json = File.ReadAllText(_configPath);
                var cfg = JsonSerializer.Deserialize<AgentConfig>(json);
                if (cfg != null) return cfg;
            }
            catch { }
        }

        var defaultCfg = new AgentConfig
        {
            ServerUrl = DetectDefaultServerUrl()
        };
        Save(defaultCfg);
        return defaultCfg;
    }

    public void Save(AgentConfig config)
    {
        var json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(_configPath, json);
    }

    public static string GetServerBaseUrl(string serverUrl)
    {
        if (Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri))
        {
            return $"{uri.Scheme}://{uri.Authority}";
        }
        return "http://172.16.199.2";
    }

    private static string DetectDefaultServerUrl()
    {
        if (Directory.Exists(@"D:\Acer-File"))
        {
            return "http://192.168.100.243/api/system-status";
        }

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        var ip = ua.Address.ToString();
                        if (ip.StartsWith("172.16.") && !ip.EndsWith(".255"))
                        {
                            var parts = ip.Split('.');
                            if (parts.Length == 4)
                            {
                                return $"http://{parts[0]}.{parts[1]}.{parts[2]}.2/api/system-status";
                            }
                        }
                    }
                }
            }
        }
        catch { }

        return "http://172.16.199.2/api/system-status";
    }
}
