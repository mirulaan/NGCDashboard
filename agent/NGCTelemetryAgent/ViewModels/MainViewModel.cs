using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using NGCTelemetryAgent.Models;
using NGCTelemetryAgent.Services;

namespace NGCTelemetryAgent.ViewModels;

public sealed class SsdGridItem
{
    public string DriveLetter { get; init; } = "";
    public string DiskModel { get; init; } = "";
    public string WearText { get; init; } = "";
    public string TempText { get; init; } = "";
    public string CapacityText { get; init; } = "";
    public string SpareText { get; init; } = "";
    public string CriticalWarningText { get; init; } = "-";
    public string MediaErrorsText { get; init; } = "-";
    public string UnsafeShutdownsText { get; init; } = "-";
    public string HealthStatus { get; init; } = "PASSED";
    public bool IsHealthy => HealthStatus == "PASSED";
}

public sealed class KeyValueRow
{
    public string Key { get; init; } = "";
    public string Value { get; init; } = "";
    public string Status { get; init; } = "";
    public bool IsOk { get; init; } = true;
}

public sealed class NetworkDeviceRow
{
    public string Name { get; init; } = "";
    public string Ip { get; init; } = "";
    public string Group { get; init; } = "";
    public bool Online { get; init; }
    public string StatusText => Online ? "ONLINE" : "OFFLINE";
}

public sealed class NetworkDeviceGroupItem
{
    public string InterfaceName { get; init; } = "";
    public string SummaryText { get; init; } = "";
    public bool AllOnline { get; init; }
    public List<NetworkDeviceRow> Devices { get; init; } = new();
}

public sealed class MainViewModel : ViewModelBase, IDisposable
{
    private readonly AgentConfig _config;
    private readonly ConfigService _configService;
    private readonly LogService _logService;
    private readonly HardwareSensorService _sensorService;
    private readonly TelemetryCollectorService _collector;
    private readonly TelemetryDispatcherService _dispatcher;
    private readonly DailyBackupService _backupService;
    private readonly AgentUpdateService _updateService;
    private readonly Dispatcher _uiDispatcher;
    private readonly DispatcherTimer _vitalsTimer;
    private readonly Stopwatch _uptime = Stopwatch.StartNew();

    private string _currentPlant = "9";
    private string _currentLine = "93";
    private string _currentSide = "L";
    private UpdateInfo? _pendingUpdateInfo;

    // Header & Footer
    private string _stationIdentity = "Plant -- | Line -- | Side -- | IP: --";
    private string _agentVersionText = $"v{AgentInfo.CurrentAssemblyVersion}";
    private string _serviceStatusText = "ACTIVE";
    private string _footerPushStatus = "Initializing telemetry...";
    private string _footerSensorHealth = "Sensors: Initializing...";
    private bool _isPawnIoHealthy;
    private string _footerUptime = "00:00:00";

    // Inline Update Banner
    private bool _isUpdateBannerVisible;
    private string _updateBannerText = "";

    // Overview Hardware KPIs
    private string _cpuTempText = "-- °C";
    private string _cpuLoadText = "Load: -- %";
    private string _cpuThrottleText = "Throttling: No";
    private bool _isCpuThrottling;

    private string _gpuTempText = "-- °C";
    private string _gpuPowerClockText = "Power: -- W | Clock: -- MHz";
    private string _gpuVramText = "VRAM: -- / -- MB";

    private string _dispatchStatusText = "Pending";
    private string _dispatchTargetText = "";
    private bool _isDispatchHealthy = true;

    // Vision & Versions
    private string _skuModeBadgeText = "COLOR (Mode 0)";
    private string _visionLastAuditText = "Audited: --:--:--";

    // Network Devices Tab
    private string _networkOnlineSummaryText = "ONLINE: -";
    private string _networkOfflineSummaryText = "OFFLINE: -";
    private bool _hasOfflineNetworkDevices;
    private string _networkLastCheckedText = "Checked: --:--:--";
    private bool _isPingingNetwork;
    private bool _enableEth4PoeSwitch;

    // Infra Health Tab
    private readonly InfraHealthService _infraHealthService = new();
    private string _infraStatusBadge = "CHECKING";
    private string _infraStatusReason = "Checking uplink & server reachability...";
    private string _infraLastCheckedText = "Checked: --:--:--";
    private string _infraUplinkSpeed = "--";
    private string _infraUplinkDetail = "Adapter: --";
    private string _infraServerHttpText = "--";
    private string _infraServerPingText = "Server Ping: --";
    private string _infraGatewayPingText = "Gateway: --";
    private string _infraPacketErrorsText = "RxErr: 0 | TxErr: 0 | Discards: 0";
    private bool _isInfraHealthy = true;
    private bool _isInfraDegraded;
    private bool _isInfraCritical;
    private bool _isCheckingInfra;

    // Backup Card
    private string _backupScheduleDisplay = "18:00:00";
    private string _backupStatusBadge = "PENDING";
    private string _backupLastRunText = "Last Run: Never";

    // Software Update Card
    private string _installedVersionText = AgentInfo.CurrentAssemblyVersion;
    private string _serverLatestVersionText = "Not checked";
    private string _updatePolicyStatusText = "Idle";
    private double _updateProgressValue;
    private bool _isUpdateProgressVisible;
    private bool _canInstallUpdate;

    // Config Form
    private string _cfgServerUrl = "";
    private int _cfgPushInterval = 300;
    private string _cfgBackupSchedule = "18:00:00";
    private string _cfgSftpHost = "";
    private int _cfgSftpPort = 22;
    private string _cfgSftpUser = "";
    private string _cfgSftpPass = "";
    private bool _cfgAutoStart = true;
    private bool _cfgStartMinimized = true;
    private string _settingsSavedMessage = "";

    // Logs
    private string _logsText = "";

    public MainViewModel(
        AgentConfig config,
        ConfigService configService,
        LogService logService,
        HardwareSensorService sensorService,
        TelemetryCollectorService collector,
        TelemetryDispatcherService dispatcher,
        DailyBackupService backupService,
        AgentUpdateService updateService)
    {
        _config = config;
        _configService = configService;
        _logService = logService;
        _sensorService = sensorService;
        _collector = collector;
        _dispatcher = dispatcher;
        _backupService = backupService;
        _updateService = updateService;
        _uiDispatcher = System.Windows.Application.Current.Dispatcher;

        LoadConfigIntoForm();
        _enableEth4PoeSwitch = _config.EnableEth4PoeSwitch;

        PushNowCommand = new AsyncRelayCommand(PushNowAsync);
        RefreshAuditCommand = new RelayCommand(RefreshVisionAuditing);
        PingNowCommand = new AsyncRelayCommand(RefreshNetworkDevicesAsync);
        CheckInfraNowCommand = new AsyncRelayCommand(RefreshInfraHealthAsync);
        RunBackupNowCommand = new AsyncRelayCommand(RunBackupNowAsync);
        CheckUpdatesCommand = new AsyncRelayCommand(CheckForUpdatesAsync);
        InstallUpdateCommand = new AsyncRelayCommand(InstallUpdateAsync, () => CanInstallUpdate);
        SaveSettingsCommand = new RelayCommand(SaveSettings);
        CopyLogsCommand = new RelayCommand(CopyLogs);
        ClearLogsCommand = new RelayCommand(() => _logService.Clear());

        _logService.LogAdded += OnLogAdded;
        _logService.LogsCleared += () => _uiDispatcher.BeginInvoke(() => LogsText = "");
        _dispatcher.TelemetryPushed += () => _uiDispatcher.BeginInvoke(RefreshHardwareVitals);
        _dispatcher.UpdatePolicyReceived += OnUpdatePolicyReceived;

        foreach (var entry in _logService.GetEntries())
        {
            _logsText += entry + Environment.NewLine;
        }

        _vitalsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _vitalsTimer.Tick += (_, _) => RefreshHardwareVitals();
        _vitalsTimer.Start();

        RefreshHardwareVitals();
        RefreshVisionAuditing();
        _ = RefreshNetworkDevicesAsync();
        _ = RefreshInfraHealthAsync();
    }

    public ObservableCollection<SsdGridItem> SsdItems { get; } = new();
    public ObservableCollection<KeyValueRow> VisionModels { get; } = new();
    public ObservableCollection<KeyValueRow> SoftwareVersions { get; } = new();
    public ObservableCollection<NetworkDeviceGroupItem> NetworkDeviceGroups { get; } = new();
    public ObservableCollection<NetworkAdapterHealth> InfraAdapters { get; } = new();

    public ICommand PushNowCommand { get; }
    public ICommand RefreshAuditCommand { get; }
    public ICommand PingNowCommand { get; }
    public ICommand CheckInfraNowCommand { get; }
    public ICommand RunBackupNowCommand { get; }
    public ICommand CheckUpdatesCommand { get; }
    public ICommand InstallUpdateCommand { get; }
    public ICommand SaveSettingsCommand { get; }
    public ICommand CopyLogsCommand { get; }
    public ICommand ClearLogsCommand { get; }

    #region Properties
    public string StationIdentity { get => _stationIdentity; set => SetProperty(ref _stationIdentity, value); }
    public string AgentVersionText { get => _agentVersionText; set => SetProperty(ref _agentVersionText, value); }
    public string ServiceStatusText { get => _serviceStatusText; set => SetProperty(ref _serviceStatusText, value); }
    public string FooterPushStatus { get => _footerPushStatus; set => SetProperty(ref _footerPushStatus, value); }
    public string FooterSensorHealth { get => _footerSensorHealth; set => SetProperty(ref _footerSensorHealth, value); }
    public bool IsPawnIoHealthy { get => _isPawnIoHealthy; set => SetProperty(ref _isPawnIoHealthy, value); }
    public string FooterUptime { get => _footerUptime; set => SetProperty(ref _footerUptime, value); }

    public bool IsUpdateBannerVisible { get => _isUpdateBannerVisible; set => SetProperty(ref _isUpdateBannerVisible, value); }
    public string UpdateBannerText { get => _updateBannerText; set => SetProperty(ref _updateBannerText, value); }

    public string CpuTempText { get => _cpuTempText; set => SetProperty(ref _cpuTempText, value); }
    public string CpuLoadText { get => _cpuLoadText; set => SetProperty(ref _cpuLoadText, value); }
    public string CpuThrottleText { get => _cpuThrottleText; set => SetProperty(ref _cpuThrottleText, value); }
    public bool IsCpuThrottling { get => _isCpuThrottling; set => SetProperty(ref _isCpuThrottling, value); }

    public string GpuTempText { get => _gpuTempText; set => SetProperty(ref _gpuTempText, value); }
    public string GpuPowerClockText { get => _gpuPowerClockText; set => SetProperty(ref _gpuPowerClockText, value); }
    public string GpuVramText { get => _gpuVramText; set => SetProperty(ref _gpuVramText, value); }

    public string DispatchStatusText { get => _dispatchStatusText; set => SetProperty(ref _dispatchStatusText, value); }
    public string DispatchTargetText { get => _dispatchTargetText; set => SetProperty(ref _dispatchTargetText, value); }
    public bool IsDispatchHealthy { get => _isDispatchHealthy; set => SetProperty(ref _isDispatchHealthy, value); }

    public string SkuModeBadgeText { get => _skuModeBadgeText; set => SetProperty(ref _skuModeBadgeText, value); }
    public string VisionLastAuditText { get => _visionLastAuditText; set => SetProperty(ref _visionLastAuditText, value); }

    public string NetworkOnlineSummaryText { get => _networkOnlineSummaryText; set => SetProperty(ref _networkOnlineSummaryText, value); }
    public string NetworkOfflineSummaryText { get => _networkOfflineSummaryText; set => SetProperty(ref _networkOfflineSummaryText, value); }
    public bool HasOfflineNetworkDevices { get => _hasOfflineNetworkDevices; set => SetProperty(ref _hasOfflineNetworkDevices, value); }
    public string NetworkLastCheckedText { get => _networkLastCheckedText; set => SetProperty(ref _networkLastCheckedText, value); }
    public bool IsPingingNetwork { get => _isPingingNetwork; set => SetProperty(ref _isPingingNetwork, value); }

    public string InfraStatusBadge { get => _infraStatusBadge; set => SetProperty(ref _infraStatusBadge, value); }
    public string InfraStatusReason { get => _infraStatusReason; set => SetProperty(ref _infraStatusReason, value); }
    public string InfraLastCheckedText { get => _infraLastCheckedText; set => SetProperty(ref _infraLastCheckedText, value); }
    public string InfraUplinkSpeed { get => _infraUplinkSpeed; set => SetProperty(ref _infraUplinkSpeed, value); }
    public string InfraUplinkDetail { get => _infraUplinkDetail; set => SetProperty(ref _infraUplinkDetail, value); }
    public string InfraServerHttpText { get => _infraServerHttpText; set => SetProperty(ref _infraServerHttpText, value); }
    public string InfraServerPingText { get => _infraServerPingText; set => SetProperty(ref _infraServerPingText, value); }
    public string InfraGatewayPingText { get => _infraGatewayPingText; set => SetProperty(ref _infraGatewayPingText, value); }
    public string InfraPacketErrorsText { get => _infraPacketErrorsText; set => SetProperty(ref _infraPacketErrorsText, value); }
    public bool IsInfraHealthy { get => _isInfraHealthy; set => SetProperty(ref _isInfraHealthy, value); }
    public bool IsInfraDegraded { get => _isInfraDegraded; set => SetProperty(ref _isInfraDegraded, value); }
    public bool IsInfraCritical { get => _isInfraCritical; set => SetProperty(ref _isInfraCritical, value); }
    public bool EnableEth4PoeSwitch
    {
        get => _enableEth4PoeSwitch;
        set
        {
            if (SetProperty(ref _enableEth4PoeSwitch, value))
            {
                _config.EnableEth4PoeSwitch = value;
                _configService.Save(_config);
                _logService.Log($"Eth4 (POE Switch) monitoring {(value ? "ENABLED" : "DISABLED")} (saved to config.json).", "INFO");
                _ = RefreshNetworkDevicesAsync();
            }
        }
    }

    public string BackupScheduleDisplay { get => _backupScheduleDisplay; set => SetProperty(ref _backupScheduleDisplay, value); }
    public string BackupStatusBadge { get => _backupStatusBadge; set => SetProperty(ref _backupStatusBadge, value); }
    public string BackupLastRunText { get => _backupLastRunText; set => SetProperty(ref _backupLastRunText, value); }

    public string InstalledVersionText { get => _installedVersionText; set => SetProperty(ref _installedVersionText, value); }
    public string ServerLatestVersionText { get => _serverLatestVersionText; set => SetProperty(ref _serverLatestVersionText, value); }
    public string UpdatePolicyStatusText { get => _updatePolicyStatusText; set => SetProperty(ref _updatePolicyStatusText, value); }
    public double UpdateProgressValue { get => _updateProgressValue; set => SetProperty(ref _updateProgressValue, value); }
    public bool IsUpdateProgressVisible { get => _isUpdateProgressVisible; set => SetProperty(ref _isUpdateProgressVisible, value); }
    public bool CanInstallUpdate
    {
        get => _canInstallUpdate;
        set
        {
            if (SetProperty(ref _canInstallUpdate, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public string CfgServerUrl { get => _cfgServerUrl; set => SetProperty(ref _cfgServerUrl, value); }
    public int CfgPushInterval { get => _cfgPushInterval; set => SetProperty(ref _cfgPushInterval, value); }
    public string CfgBackupSchedule { get => _cfgBackupSchedule; set => SetProperty(ref _cfgBackupSchedule, value); }
    public string CfgSftpHost { get => _cfgSftpHost; set => SetProperty(ref _cfgSftpHost, value); }
    public int CfgSftpPort { get => _cfgSftpPort; set => SetProperty(ref _cfgSftpPort, value); }
    public string CfgSftpUser { get => _cfgSftpUser; set => SetProperty(ref _cfgSftpUser, value); }
    public string CfgSftpPass { get => _cfgSftpPass; set => SetProperty(ref _cfgSftpPass, value); }
    public bool CfgAutoStart { get => _cfgAutoStart; set => SetProperty(ref _cfgAutoStart, value); }
    public bool CfgStartMinimized { get => _cfgStartMinimized; set => SetProperty(ref _cfgStartMinimized, value); }
    public string SettingsSavedMessage { get => _settingsSavedMessage; set => SetProperty(ref _settingsSavedMessage, value); }

    public string LogsText { get => _logsText; set => SetProperty(ref _logsText, value); }
    #endregion

    public void RefreshHardwareVitals()
    {
        try
        {
            var payload = _collector.Collect(_backupService.CurrentStatus, includeNetworkProbe: false);

            _currentPlant = payload.Plant;
            _currentLine = payload.Line;
            _currentSide = payload.Tier1.StartsWith("L", StringComparison.OrdinalIgnoreCase) ? "L" : "R";

            StationIdentity = $"Plant {payload.Plant}  |  Line {payload.Line}  |  Side {payload.Tier1}-{payload.Tier2}  |  IP: {(string.IsNullOrEmpty(payload.IpAddress) ? "Detecting..." : payload.IpAddress)}";

            var cpuTemp = payload.PcThermal.GetValueOrDefault("CPU Temp", "N/A");
            var cpuLoad = payload.PcThermal.GetValueOrDefault("CPU Load Percent", "N/A");
            var cpuThrottle = payload.PcThermal.GetValueOrDefault("CPU Thermal Throttle", "No");

            CpuTempText = cpuTemp != "N/A" ? $"{cpuTemp} °C" : "N/A";
            CpuLoadText = $"Load: {cpuLoad}%";
            CpuThrottleText = cpuThrottle == "Yes" ? "Throttling: YES" : "Throttling: Normal";
            IsCpuThrottling = cpuThrottle == "Yes";

            var gpuTemp = payload.PcThermal.GetValueOrDefault("GPU Temp", "N/A");
            var gpuPower = payload.PcThermal.GetValueOrDefault("GPU Power", "N/A");
            var gpuClock = payload.PcThermal.GetValueOrDefault("GPU Clock", "N/A");
            var vramUsed = payload.PcThermal.GetValueOrDefault("GPU VRAM Used MB", "0");
            var vramTotal = payload.PcThermal.GetValueOrDefault("GPU VRAM Total MB", "0");

            GpuTempText = gpuTemp != "N/A" ? $"{gpuTemp} °C" : "N/A";
            GpuPowerClockText = $"Power: {gpuPower} W  |  Clock: {gpuClock} MHz";
            GpuVramText = $"VRAM: {vramUsed} / {vramTotal} MB";

            SsdItems.Clear();
            foreach (var ssd in payload.SsdStatus.OrderBy(s => s.DriveLetter))
            {
                int freePct = ssd.TotalSpaceGB > 0 ? (int)Math.Round(ssd.RemainingSpaceGB / ssd.TotalSpaceGB * 100) : 0;
                SsdItems.Add(new SsdGridItem
                {
                    DriveLetter = ssd.DriveLetter,
                    DiskModel = ssd.DiskModel,
                    WearText = $"{ssd.PercentageUsed}%",
                    TempText = $"{ssd.TemperatureCelsius} °C",
                    CapacityText = $"{ssd.RemainingSpaceGB:F1} / {ssd.TotalSpaceGB:F1} GB ({freePct}%)",
                    SpareText = $"{ssd.AvailableSparePercent}%",
                    CriticalWarningText = ssd.CriticalWarning.HasValue ? $"0x{ssd.CriticalWarning.Value:X2}" : "-",
                    MediaErrorsText = ssd.MediaErrors?.ToString() ?? "-",
                    UnsafeShutdownsText = ssd.UnsafeShutdowns?.ToString() ?? "-",
                    HealthStatus = ssd.HealthStatus
                });
            }

            // Dispatch & Footer
            DispatchTargetText = _config.ServerUrl;
            if (_dispatcher.LastSuccessfulPush.HasValue)
            {
                DispatchStatusText = $"Synced ({_dispatcher.LastSuccessfulPush.Value:HH:mm:ss})";
                IsDispatchHealthy = true;
                FooterPushStatus = $"Last Push: {_dispatcher.LastSuccessfulPush.Value:HH:mm:ss} OK  •  {_config.ServerUrl}";
            }
            else if (!string.IsNullOrEmpty(_dispatcher.LastPushError))
            {
                DispatchStatusText = "Push Warning";
                IsDispatchHealthy = false;
                FooterPushStatus = $"Dispatch Warning: {_dispatcher.LastPushError}";
            }

            // Backup Card
            var bStatus = _backupService.CurrentStatus;
            BackupScheduleDisplay = _config.BackupScheduleTime;
            BackupStatusBadge = bStatus.Status;
            BackupLastRunText = string.IsNullOrEmpty(bStatus.LastBackupTime)
                ? "Last Run: Pending"
                : $"Last Run: {bStatus.LastBackupTime} ({bStatus.ZipSizeMB:F1} MB)";

            IsPawnIoHealthy = _sensorService.IsPawnIoHealthy;
            FooterSensorHealth = _sensorService.SensorSourceSummary;
            var up = _uptime.Elapsed;
            FooterUptime = $"Uptime: {(int)up.TotalHours:D2}:{up.Minutes:D2}:{up.Seconds:D2}";
        }
        catch { }
    }

    public void RefreshVisionAuditing()
    {
        try
        {
            var payload = _collector.Collect(_backupService.CurrentStatus, includeNetworkProbe: false);

            var sku = payload.ConfigModel.GetValueOrDefault("SkuMode", "0");
            var skuText = sku switch { "1" => "BLACK", "2" => "WHITE", _ => "COLOR" };
            SkuModeBadgeText = $"{skuText} (Mode {sku})";
            VisionLastAuditText = $"Audited: {DateTime.Now:HH:mm:ss}";

            VisionModels.Clear();
            foreach (var kvp in payload.ConfigModel.Where(k => k.Key != "SkuMode"))
            {
                VisionModels.Add(new KeyValueRow
                {
                    Key = kvp.Key,
                    Value = kvp.Value,
                    IsOk = !string.Equals(kvp.Value, "not set", StringComparison.OrdinalIgnoreCase)
                });
            }

            SoftwareVersions.Clear();
            foreach (var kvp in payload.Version)
            {
                bool ok = kvp.Value != "-" && kvp.Value != "N/A" && kvp.Value != "Unknown" && kvp.Value != "Not Found";
                SoftwareVersions.Add(new KeyValueRow
                {
                    Key = kvp.Key,
                    Value = kvp.Value,
                    Status = ok ? "VERIFIED" : "MISSING",
                    IsOk = ok
                });
            }
        }
        catch (Exception ex)
        {
            _logService.Log($"Vision audit failed: {ex.Message}", "ERROR");
        }
    }

    public async Task RefreshNetworkDevicesAsync()
    {
        if (IsPingingNetwork) return;

        try
        {
            IsPingingNetwork = true;
            var devices = await _collector.ProbeNetworkDevicesAsync(_currentSide);

            await _uiDispatcher.InvokeAsync(() =>
            {
                var total = devices.Count;
                var online = devices.Count(d => d.Online);
                var offline = total - online;

                NetworkOnlineSummaryText = $"ONLINE: {online}/{total}";
                NetworkOfflineSummaryText = $"OFFLINE: {offline}";
                HasOfflineNetworkDevices = offline > 0;
                NetworkLastCheckedText = $"Checked: {DateTime.Now:HH:mm:ss}";

                NetworkDeviceGroups.Clear();
                foreach (var group in devices.GroupBy(d => d.Interface))
                {
                    var list = group.ToList();
                    var gOnline = list.Count(d => d.Online);
                    NetworkDeviceGroups.Add(new NetworkDeviceGroupItem
                    {
                        InterfaceName = group.Key.ToUpperInvariant(),
                        SummaryText = $"{gOnline}/{list.Count} ONLINE",
                        AllOnline = gOnline == list.Count,
                        Devices = list.Select(d => new NetworkDeviceRow
                        {
                            Name = d.Name,
                            Ip = d.Ip,
                            Group = d.Group,
                            Online = d.Online
                        }).ToList()
                    });
                }
            });
        }
        catch (Exception ex)
        {
            _logService.Log($"Network device ping probe failed: {ex.Message}", "WARNING");
        }
        finally
        {
            IsPingingNetwork = false;
        }
    }

    public async Task RefreshInfraHealthAsync()
    {
        if (_isCheckingInfra) return;
        _isCheckingInfra = true;
        try
        {
            var infra = await _infraHealthService.CheckAsync(_config.ServerUrl);
            await _uiDispatcher.InvokeAsync(() =>
            {
                InfraStatusBadge = infra.Status;
                InfraStatusReason = infra.StatusReason;
                InfraLastCheckedText = $"Checked: {DateTime.Now:HH:mm:ss}";
                IsInfraHealthy = infra.Status == "HEALTHY";
                IsInfraDegraded = infra.Status == "DEGRADED";
                IsInfraCritical = infra.Status == "CRITICAL";

                InfraUplinkSpeed = infra.LinkSpeed;
                InfraUplinkDetail = string.IsNullOrEmpty(infra.AdapterName)
                    ? "No 172.16.x.x adapter active"
                    : $"Adapter: {infra.AdapterName} ({infra.LinkSpeedMbps} Mbps)";

                InfraServerHttpText = infra.ServerHttpStatus.HasValue
                    ? $"HTTP {infra.ServerHttpStatus.Value} ({infra.ServerHttpLatencyMs} ms)"
                    : "Unreachable";
                InfraServerPingText = !string.IsNullOrEmpty(infra.ServerIp)
                    ? $"Server {infra.ServerIp} • Ping: {(infra.ServerPingMs.HasValue ? $"{infra.ServerPingMs} ms" : "Timeout")}"
                    : "Server IP unknown";

                InfraGatewayPingText = !string.IsNullOrEmpty(infra.GatewayIp)
                    ? $"{infra.GatewayIp} ({(infra.GatewayReachable ? $"{infra.GatewayPingMs} ms" : "Unreachable")})"
                    : "No Gateway";
                InfraPacketErrorsText = $"RxErr: {infra.RxErrors}  |  TxErr: {infra.TxErrors}  |  Discards: {infra.RxDiscards + infra.TxDiscards}";

                InfraAdapters.Clear();
                foreach (var adapter in infra.Adapters)
                {
                    InfraAdapters.Add(adapter);
                }
            });
        }
        catch (Exception ex)
        {
            _logService.Log($"Infra health check failed: {ex.Message}", "ERROR");
        }
        finally
        {
            _isCheckingInfra = false;
        }
    }

    public async Task PushNowAsync()
    {
        await _dispatcher.PushNowAsync();
        RefreshHardwareVitals();
    }

    public async Task RunBackupNowAsync()
    {
        await _backupService.RunBackupAsync(isManual: true);
        RefreshHardwareVitals();
    }

    public async Task CheckForUpdatesAsync()
    {
        try
        {
            UpdatePolicyStatusText = "Checking server...";
            var info = await _updateService.CheckForUpdatesAsync(_currentPlant, _currentLine, _currentSide);
            if (info == null)
            {
                UpdatePolicyStatusText = "No manifest returned.";
                return;
            }

            ApplyUpdateInfoToUi(info);
            _logService.Log($"Update check: Installed v{AgentInfo.CurrentAssemblyVersion}, Server v{info.LatestVersion}, Available={info.UpdateAvailable}, Force={info.ForceUpdate}");
        }
        catch (Exception ex)
        {
            UpdatePolicyStatusText = $"Check failed: {ex.Message}";
            _logService.Log($"Update check failed: {ex.Message}", "ERROR");
        }
    }

    private async Task InstallUpdateAsync()
    {
        if (_pendingUpdateInfo == null) return;

        IsUpdateProgressVisible = true;
        UpdateProgressValue = 0;
        CanInstallUpdate = false;

        var progress = new Progress<double>(p => _uiDispatcher.BeginInvoke(() => UpdateProgressValue = p));
        await _updateService.InstallUpdateAsync(
            _pendingUpdateInfo,
            progress,
            status => _uiDispatcher.BeginInvoke(() =>
            {
                UpdatePolicyStatusText = status;
                UpdateBannerText = status;
            }));
    }

    private void OnUpdatePolicyReceived(UpdateInfo info)
    {
        _uiDispatcher.BeginInvoke(() => ApplyUpdateInfoToUi(info));

        if (info.ForceUpdate && !_updateService.ShouldSkipForceNonce(info.ForceNonce))
        {
            _logService.Log($"Server-side Force Update received (v{info.LatestVersion}, scope={info.PolicyScope}, nonce={info.ForceNonce}).", "WARNING");
            _ = Task.Run(async () =>
            {
                _ = _uiDispatcher.BeginInvoke(() =>
                {
                    IsUpdateBannerVisible = true;
                    UpdateBannerText = $"Force Update to v{info.LatestVersion} in progress...";
                    IsUpdateProgressVisible = true;
                });

                var progress = new Progress<double>(p => _uiDispatcher.BeginInvoke(() => UpdateProgressValue = p));
                await _updateService.InstallUpdateAsync(
                    info,
                    progress,
                    status => _uiDispatcher.BeginInvoke(() =>
                    {
                        UpdatePolicyStatusText = status;
                        UpdateBannerText = status;
                    }));
            });
        }
    }

    private void ApplyUpdateInfoToUi(UpdateInfo info)
    {
        _pendingUpdateInfo = info;
        ServerLatestVersionText = string.IsNullOrEmpty(info.LatestVersion) ? "Unknown" : $"v{info.LatestVersion}";
        CanInstallUpdate = info.UpdateAvailable || info.ForceUpdate;

        if (info.ForceUpdate)
        {
            UpdatePolicyStatusText = $"Force update policy active ({info.PolicyScope})";
            IsUpdateBannerVisible = true;
            UpdateBannerText = $"Admin force-update to v{info.LatestVersion} ready.";
        }
        else if (info.UpdateAvailable)
        {
            UpdatePolicyStatusText = $"Update v{info.LatestVersion} available";
            IsUpdateBannerVisible = true;
            UpdateBannerText = $"New agent version v{info.LatestVersion} is available.";
        }
        else
        {
            UpdatePolicyStatusText = "Up to date";
            IsUpdateBannerVisible = false;
        }
    }

    private void LoadConfigIntoForm()
    {
        CfgServerUrl = _config.ServerUrl;
        CfgPushInterval = _config.PushIntervalSeconds;
        CfgBackupSchedule = _config.BackupScheduleTime;
        CfgSftpHost = _config.SftpHost;
        CfgSftpPort = _config.SftpPort;
        CfgSftpUser = _config.SftpUser;
        CfgSftpPass = _config.SftpPass;
        CfgAutoStart = _config.AutoStart;
        CfgStartMinimized = _config.StartMinimized;
    }

    private void SaveSettings()
    {
        _config.ServerUrl = CfgServerUrl.Trim();
        _config.PushIntervalSeconds = Math.Max(30, CfgPushInterval);
        _config.BackupScheduleTime = CfgBackupSchedule.Trim();
        _config.SftpHost = CfgSftpHost.Trim();
        _config.SftpPort = CfgSftpPort;
        _config.SftpUser = CfgSftpUser.Trim();
        _config.SftpPass = CfgSftpPass;
        _config.AutoStart = CfgAutoStart;
        _config.StartMinimized = CfgStartMinimized;

        _configService.Save(_config);

        if (_config.AutoStart && !string.IsNullOrEmpty(Environment.ProcessPath))
        {
            TaskSchedulerManager.RegisterAutoStart(Environment.ProcessPath, msg => _logService.Log(msg));
        }

        SettingsSavedMessage = $"Settings saved at {DateTime.Now:HH:mm:ss}";
        _logService.Log("Configuration saved and Task Scheduler synced.", "SUCCESS");
    }

    private void OnLogAdded(string line)
    {
        _uiDispatcher.BeginInvoke(() =>
        {
            LogsText = string.Join(Environment.NewLine, _logService.GetEntries());
        });
    }

    private void CopyLogs()
    {
        try
        {
            System.Windows.Clipboard.SetText(LogsText);
        }
        catch { }
    }

    public void Dispose()
    {
        _vitalsTimer.Stop();
        _logService.LogAdded -= OnLogAdded;
    }
}
