using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using NGCTelemetryAgent.Models;

namespace NGCTelemetryAgent.Services;

public class TelemetryCollectorService
{
    private readonly AgentConfig _config;
    private readonly HardwareSensorService _sensors;
    private readonly InfraHealthService _infraHealth = new();
    private readonly Stopwatch _uptime = Stopwatch.StartNew();

    public TelemetryCollectorService(AgentConfig config, HardwareSensorService sensors)
    {
        _config = config;
        _sensors = sensors;
    }

    public TelemetryPayload Collect(BackupStatus? currentBackupStatus = null, bool includeNetworkProbe = true)
    {
        var payload = new TelemetryPayload
        {
            Agent = new AgentInfo
            {
                Version = AgentInfo.CurrentAssemblyVersion,
                UptimeSeconds = (long)_uptime.Elapsed.TotalSeconds,
                PushIntervalSeconds = _config.PushIntervalSeconds
            },
            BackupStatus = currentBackupStatus
        };

        ExtractIdentity(payload);
        payload.IpAddress = DetectLocal172Ip();
        ExtractVisionConfig(payload);
        ExtractFileVersions(payload);
        ExtractStorageHealth(payload);
        ExtractThermals(payload);

        // 6. Local Network Device Reachability & Infra Health (Parallel ICMP Ping / NIC Link Check)
        if (includeNetworkProbe)
        {
            payload.NetworkDevices = ProbeNetworkDevicesAsync(payload.Tier1).GetAwaiter().GetResult();
            payload.InfraHealth = _infraHealth.CheckAsync(_config.ServerUrl).GetAwaiter().GetResult();
        }

        return payload;
    }

    private static void ExtractIdentity(TelemetryPayload payload)
    {
        const string xmlPath = @"C:\Hardware\PC_Info.xml";
        if (File.Exists(xmlPath))
        {
            try
            {
                // Use XDocument + LocalName so LabVIEW xmlns="..." namespaces never break node lookup
                var doc = XDocument.Load(xmlPath);
                foreach (var node in doc.Descendants().Where(e => e.Name.LocalName == "String"))
                {
                    var name = node.Elements().FirstOrDefault(e => e.Name.LocalName == "Name")?.Value?.Trim();
                    var val = node.Elements().FirstOrDefault(e => e.Name.LocalName == "Val")?.Value?.Trim() ?? "";

                    switch (name)
                    {
                        case "P_str": payload.Plant = val; break;
                        case "L_str": payload.Line = val; break;
                        case "T1_str": payload.Tier1 = val; break;
                        case "T2_str": payload.Tier2 = val; break;
                    }
                }
            }
            catch { }
        }

        if (string.IsNullOrEmpty(payload.Plant)) payload.Plant = "9";
        if (string.IsNullOrEmpty(payload.Line)) payload.Line = "93";
        if (string.IsNullOrEmpty(payload.Tier1)) payload.Tier1 = "L";
        if (string.IsNullOrEmpty(payload.Tier2)) payload.Tier2 = "1";
    }

    private static void ExtractVisionConfig(TelemetryPayload payload)
    {
        var config = payload.ConfigModel;
        config["SkuMode"] = "0";
        config["Post"] = "not set";
        config["NoGlove"] = "not set";
        config["Pre"] = "not set";
        config["GSS Defect"] = "not set";
        config["Post Black"] = "not set";
        config["NoGlove Black"] = "not set";
        config["Pre Black"] = "not set";
        config["GSS Black"] = "not set";
        config["GSS Machine"] = "not set";

        const string jsonPath = @"C:\Accusys\HAIVIs\appsettings.json";
        bool jsonParsed = false;

        if (File.Exists(jsonPath))
        {
            try
            {
                var json = File.ReadAllText(jsonPath);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                // Production structure: skuType.skuMode, skuType.color.*, skuType.black.*
                if (root.TryGetProperty("skuType", out var skuType))
                {
                    config["SkuMode"] = FormatEmpty(GetJsonString(skuType, "skuMode"));
                    if (config["SkuMode"] == "not set") config["SkuMode"] = "0";

                    if (skuType.TryGetProperty("color", out var color))
                    {
                        config["Post"] = FormatEmpty(GetNestedString(color, "POST_TOP_1", "objectDetectionDL", "dlModel"));
                        config["NoGlove"] = FormatEmpty(GetNestedString(color, "POST_TOP_1", "resizeRotatedBlob", "noGloveDlModel"));
                        config["Pre"] = FormatEmpty(GetNestedString(color, "PRE_TOP", "objectDetectionDL", "dlModel"));
                        config["GSS Defect"] = FormatEmpty(GetNestedString(color, "GSS_TOP", "defectDL", "dlModel"));
                        config["GSS Machine"] = FormatEmpty(GetNestedString(color, "GSS_TOP", "machineModel", "dlModel"));
                    }

                    if (skuType.TryGetProperty("black", out var black))
                    {
                        config["Post Black"] = FormatEmpty(GetNestedString(black, "POST_TOP_1", "objectDetectionDL", "dlModel"));
                        config["NoGlove Black"] = FormatEmpty(GetNestedString(black, "POST_TOP_1", "resizeRotatedBlob", "noGloveDlModel"));
                        config["Pre Black"] = FormatEmpty(GetNestedString(black, "PRE_TOP", "objectDetectionDL", "dlModel"));
                        config["GSS Black"] = FormatEmpty(GetNestedString(black, "GSS_TOP", "defectDL", "dlModel"));
                    }

                    jsonParsed = true;
                }
                else
                {
                    // Legacy flat JSON fallback
                    if (root.TryGetProperty("SkuMode", out var skuEl))
                        config["SkuMode"] = skuEl.ToString();

                    if (root.TryGetProperty("Models", out var modelsEl) && modelsEl.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in modelsEl.EnumerateObject())
                        {
                            config[prop.Name] = FormatEmpty(prop.Value.GetString());
                        }
                    }
                    jsonParsed = true;
                }
            }
            catch { }
        }

        // Fallback to C:\Accusys\vmaimodel.txt (matching Push-Telemetry.ps1)
        const string txtPath = @"C:\Accusys\vmaimodel.txt";
        if (!jsonParsed && File.Exists(txtPath))
        {
            try
            {
                var lines = File.ReadAllLines(txtPath);
                string At(int idx) => idx < lines.Length ? FormatEmpty(lines[idx]) : "not set";
                config["SkuMode"] = "0";
                config["Post"] = At(1);
                config["NoGlove"] = At(2);
                config["Pre"] = At(3);
                config["GSS Defect"] = At(4);
                config["Post Black"] = At(5);
                config["NoGlove Black"] = At(6);
                config["Pre Black"] = At(7);
                config["GSS Black"] = At(8);
                config["GSS Machine"] = At(10);
            }
            catch { }
        }
    }

    private static string FormatEmpty(string? val) =>
        string.IsNullOrWhiteSpace(val) ? "not set" : val.Trim();

    private static string? GetJsonString(JsonElement el, string prop)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var child))
        {
            return child.ValueKind == JsonValueKind.String ? child.GetString() : child.ToString();
        }
        return null;
    }

    private static string? GetNestedString(JsonElement root, params string[] path)
    {
        var current = root;
        for (int i = 0; i < path.Length - 1; i++)
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(path[i], out current))
                return null;
        }
        return GetJsonString(current, path[^1]);
    }

    private static void ExtractFileVersions(TelemetryPayload payload)
    {
        var v = payload.Version;

        // 1. .solw file (Push-Telemetry.ps1 path first: C:\Accusys\Accusys_MiddleWare, fallback C:\Program1)
        try
        {
            string? solwDir = Directory.Exists(@"C:\Accusys\Accusys_MiddleWare")
                ? @"C:\Accusys\Accusys_MiddleWare"
                : (Directory.Exists(@"C:\Program1") ? @"C:\Program1" : null);

            if (solwDir != null)
            {
                var solwFiles = Directory.GetFiles(solwDir, "*.solw");
                if (solwFiles.Length == 1)
                    v["solw"] = Path.GetFileName(solwFiles[0]);
                else if (solwFiles.Length > 1)
                    v["solw"] = $"{Path.GetFileName(solwFiles[0])} > {solwFiles.Length - 1}";
                else
                    v["solw"] = "Not Found";
            }
            else
            {
                v["solw"] = "Not Found";
            }
        }
        catch { v["solw"] = "Unknown"; }

        // 2. Accusys_MiddleWare.exe (production path first, fallback C:\Accusys\MiddleWare / C:\Program1)
        string[] mwCandidates =
        [
            @"C:\Accusys\Accusys_MiddleWare\Accusys_MiddleWare.exe",
            @"C:\Accusys\MiddleWare\Accusys_MiddleWare.exe",
            @"C:\Program1\Accusys_MiddleWare.exe"
        ];
        var mwPath = mwCandidates.FirstOrDefault(File.Exists);
        if (mwPath != null)
        {
            try { v["MiddleWare"] = FileVersionInfo.GetVersionInfo(mwPath).FileVersion ?? "Unknown"; }
            catch { v["MiddleWare"] = "Unknown"; }
        }
        else { v["MiddleWare"] = "-"; }

        // 3. DIMR_Engine.exe (dd/MM/yyyy matching Push-Telemetry.ps1)
        string[] dimrCandidates =
        [
            @"C:\Accusys\DIMR_Engine\DIMR_Engine.exe",
            @"C:\Program1\DIMR_Engine.exe"
        ];
        var dimrPath = dimrCandidates.FirstOrDefault(File.Exists);
        if (dimrPath != null)
        {
            try { v["DIMR"] = File.GetLastWriteTime(dimrPath).ToString("dd/MM/yyyy"); }
            catch { v["DIMR"] = "Unknown"; }
        }
        else { v["DIMR"] = "-"; }

        // 4. IOC.bas (C:\Hardware\IOC.bas first, fallback C:\Program1\IOC.bas)
        string[] iocCandidates =
        [
            @"C:\Hardware\IOC.bas",
            @"C:\Program1\IOC.bas"
        ];
        var iocPath = iocCandidates.FirstOrDefault(File.Exists);
        if (iocPath != null)
        {
            try { v["IOC.bas"] = File.GetLastWriteTime(iocPath).ToString("dd/MM/yyyy"); }
            catch { v["IOC.bas"] = "Unknown"; }
        }
        else { v["IOC.bas"] = "-"; }
    }

    private void ExtractStorageHealth(TelemetryPayload payload)
    {
        var drives = DriveInfo.GetDrives();
        var smartCache = new Dictionary<int, NvmeSmartSnapshot>();
        var modelCache = new Dictionary<int, string>();
        int fallbackDiskNum = 0;

        foreach (var d in drives.Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            try
            {
                var driveLetter = d.Name.TrimEnd('\\');
                var diskNum = GetPhysicalDiskNumber(driveLetter) ?? fallbackDiskNum;

                if (!smartCache.TryGetValue(diskNum, out var smart))
                {
                    smart = _sensors.ReadNvmeSmart(diskNum);
                    smartCache[diskNum] = smart;
                }

                if (!modelCache.TryGetValue(diskNum, out var diskModel))
                {
                    diskModel = GetFriendlyDiskModel(diskNum, d.VolumeLabel);
                    modelCache[diskNum] = diskModel;
                }

                var totalGb = Math.Round(d.TotalSize / (1024.0 * 1024.0 * 1024.0), 2);
                var freeGb = Math.Round(d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 2);

                payload.SsdStatus.Add(new SsdStatus
                {
                    DiskModel = diskModel,
                    PhysicalDiskNumber = diskNum,
                    DriveLetter = driveLetter,
                    TotalSpaceGB = totalGb,
                    RemainingSpaceGB = freeGb,
                    PercentageUsed = smart.PercentageUsed,
                    TemperatureCelsius = smart.TemperatureCelsius,
                    CriticalWarning = smart.CriticalWarning,
                    MediaErrors = smart.MediaErrors,
                    ErrorLogEntries = smart.ErrorLogEntries,
                    UnsafeShutdowns = smart.UnsafeShutdowns,
                    WarningTempTime = smart.WarningTempTime,
                    CriticalTempTime = smart.CriticalTempTime,
                    AvailableSpare = smart.AvailableSparePercent,
                    AvailableSparePercent = smart.AvailableSparePercent,
                    ReallocatedSectors = 0,
                    PendingSectors = 0,
                    UncorrectableErrors = (int)Math.Min(int.MaxValue, smart.MediaErrors ?? 0),
                    HealthStatus = smart.HealthStatus
                });

                fallbackDiskNum++;
            }
            catch { }
        }
    }

    private void ExtractThermals(TelemetryPayload payload)
    {
        var snap = _sensors.ReadCpuGpuVitals();
        var thermals = payload.PcThermal;

        thermals["CPU Temp"] = snap.CpuTemp;
        thermals["CPU Thermal Throttle"] = snap.CpuThermalThrottle;
        thermals["CPU Load Percent"] = snap.CpuLoadPercent;
        thermals["GPU Temp"] = snap.GpuTemp;
        thermals["GPU Power"] = snap.GpuPower;
        thermals["GPU Clock"] = snap.GpuClock;
        thermals["GPU VRAM Used MB"] = snap.GpuVramUsedMb;
        thermals["GPU VRAM Total MB"] = snap.GpuVramTotalMb;
    }

    private static string GetFriendlyDiskModel(int diskNum, string? volumeLabel)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\disk\Enum");
            var val = key?.GetValue(diskNum.ToString())?.ToString();
            if (!string.IsNullOrWhiteSpace(val))
            {
                // Format is typically SCSI\Disk&Ven_...\...
                var parts = val.Split('\\');
                if (parts.Length >= 2)
                {
                    var venProd = parts[1].Replace("Disk&Ven_", "").Replace("&Prod_", " ").Replace("_", " ").Trim();
                    if (!string.IsNullOrWhiteSpace(venProd))
                        return venProd;
                }
            }
        }
        catch { }

        return string.IsNullOrWhiteSpace(volumeLabel) ? $"PhysicalDrive {diskNum}" : $"Disk {diskNum} ({volumeLabel})";
    }

    private static int? GetPhysicalDiskNumber(string driveLetter)
    {
        const uint FILE_SHARE_READ = 0x1;
        const uint FILE_SHARE_WRITE = 0x2;
        const uint OPEN_EXISTING = 3;
        const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;

        try
        {
            using var handle = CreateFile($@"\\.\{driveLetter}", 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (handle.IsInvalid) return null;

            var sdn = new STORAGE_DEVICE_NUMBER();
            if (DeviceIoControl(handle, IOCTL_STORAGE_GET_DEVICE_NUMBER, IntPtr.Zero, 0, ref sdn, (uint)Marshal.SizeOf<STORAGE_DEVICE_NUMBER>(), out _, IntPtr.Zero))
            {
                return (int)sdn.DeviceNumber;
            }
        }
        catch { }

        return null;
    }

    private static string DetectLocal172Ip()
    {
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
                            return ip;
                    }
                }
            }

            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                        return ua.Address.ToString();
                }
            }
        }
        catch { }

        return "";
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        ref STORAGE_DEVICE_NUMBER lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_DEVICE_NUMBER
    {
        public uint DeviceType;
        public uint DeviceNumber;
        public uint PartitionNumber;
    }

    public async Task<List<NetworkDeviceStatus>> ProbeNetworkDevicesAsync(string? fallbackTier1 = null)
    {
        var targets = BuildNetworkDeviceTargets(fallbackTier1);

        var tasks = targets.Select(async target =>
        {
            bool online = false;
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(target.Ip, 500).ConfigureAwait(false);
                online = reply.Status == IPStatus.Success;
            }
            catch
            {
                online = false;
            }

            return new NetworkDeviceStatus
            {
                Interface = target.Interface,
                Group = target.Group,
                Name = target.Name,
                Ip = target.Ip,
                Online = online
            };
        });

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return results.ToList();
    }

    private List<(string Interface, string Group, string Name, string Ip)> BuildNetworkDeviceTargets(string? fallbackTier1)
    {
        var targets = new List<(string Interface, string Group, string Name, string Ip)>
        {
            // Eth1 (10gtek) - PRE
            ("Eth1 (10gtek)", "PRE", "PRE_TOP", "10.10.1.21"),
            ("Eth1 (10gtek)", "PRE", "PRE_BTM", "10.10.1.22"),
            ("Eth1 (10gtek)", "PRE", "PRE_LIC", "10.10.1.23"),

            // Eth1 (10gtek) - POST_TOP
            ("Eth1 (10gtek)", "POST_TOP", "POST_TOP_01", "10.10.1.31"),
            ("Eth1 (10gtek)", "POST_TOP", "POST_TOP_02", "10.10.1.32"),
            ("Eth1 (10gtek)", "POST_TOP", "POST_LIC_TOP", "10.10.1.33"),

            // Eth1 (10gtek) - POST_BTM
            ("Eth1 (10gtek)", "POST_BTM", "POST_BTM_01", "10.10.1.41"),
            ("Eth1 (10gtek)", "POST_BTM", "POST_BTM_02", "10.10.1.42"),
            ("Eth1 (10gtek)", "POST_BTM", "POST_LIC_BTM", "10.10.1.43"),

            // Eth1 (10gtek) - GSS
            ("Eth1 (10gtek)", "GSS", "GSS_TOP", "10.10.1.51"),
            ("Eth1 (10gtek)", "GSS", "GSS_BTM", "10.10.1.52"),
            ("Eth1 (10gtek)", "GSS", "GSS_LIC", "10.10.1.53"),

            // Eth1 (10gtek) - FV
            ("Eth1 (10gtek)", "FV", "FV_TOP", "10.10.1.61"),
            ("Eth1 (10gtek)", "FV", "FV_BTM", "10.10.1.62"),
            ("Eth1 (10gtek)", "FV", "FV_LIC", "10.10.1.63"),
        };

        // Eth4 (POE Switch) - Disabled by default via config.json (EnableEth4PoeSwitch)
        if (_config.EnableEth4PoeSwitch)
        {
            targets.Add(("Eth4 (POE Switch)", "Thermal", "Thermal_01", "10.10.2.11"));
            targets.Add(("Eth4 (POE Switch)", "Thermal", "Thermal_02", "10.10.2.12"));
            targets.Add(("Eth4 (POE Switch)", "Thermal", "Thermal_03", "10.10.2.13"));
            targets.Add(("Eth4 (POE Switch)", "Thermal", "Thermal_04", "10.10.2.14"));
            targets.Add(("Eth4 (POE Switch)", "Thermal", "Thermal_05", "10.10.2.15"));
            targets.Add(("Eth4 (POE Switch)", "Thermal", "Thermal_06", "10.10.2.16"));
            targets.Add(("Eth4 (POE Switch)", "Thermal", "Thermal_07", "10.10.2.17"));
        }

        // Eth4 (Alias) - ID reader & peer Left/Right PC
        targets.Add(("Eth4 (Alias)", "Alias", "ID_reader", "192.168.200.10"));
        var (peerName, peerIp) = ResolveEth4PeerTarget(fallbackTier1);
        targets.Add(("Eth4 (Alias)", "Peer PC", peerName, peerIp));

        // Eth3 - IO modules
        targets.Add(("Eth3", "IO", "IO_Top", "10.10.4.10"));
        targets.Add(("Eth3", "IO", "IO_Btm", "10.10.4.20"));
        targets.Add(("Eth3", "IO", "IO_LED_Array", "10.10.4.30"));

        return targets;
    }

    private static (string Name, string Ip) ResolveEth4PeerTarget(string? fallbackTier1)
    {
        try
        {
            var localIps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                var ipProps = ni.GetIPProperties();
                foreach (var addr in ipProps.UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        localIps.Add(addr.Address.ToString());
                    }
                }
            }

            if (localIps.Contains("192.168.200.1"))
            {
                return ("Right_PC", "192.168.200.2");
            }

            if (localIps.Contains("192.168.200.2"))
            {
                return ("Left_PC", "192.168.200.1");
            }
        }
        catch { }

        // Fallback to PC_Info.xml Tier1 when Eth4 alias IP is not locally present
        var tier = (fallbackTier1 ?? "").Trim().ToUpperInvariant();
        if (tier.StartsWith("R"))
        {
            return ("Left_PC", "192.168.200.1");
        }

        return ("Right_PC", "192.168.200.2");
    }
}
