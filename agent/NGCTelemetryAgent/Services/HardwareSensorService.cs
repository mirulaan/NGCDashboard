using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32.SafeHandles;

namespace NGCTelemetryAgent.Services;

public record CpuGpuSnapshot(
    string CpuTemp,
    string CpuLoadPercent,
    string CpuThermalThrottle,
    string GpuTemp,
    string GpuPower,
    string GpuClock,
    string GpuVramUsedMb,
    string GpuVramTotalMb,
    bool IsPawnIoHealthy,
    string SensorSourceSummary);

public record NvmeSmartSnapshot(
    int TemperatureCelsius,
    int PercentageUsed,
    int? CriticalWarning,
    long? MediaErrors,
    long? ErrorLogEntries,
    long? UnsafeShutdowns,
    long? WarningTempTime,
    long? CriticalTempTime,
    int AvailableSparePercent,
    string HealthStatus);

public sealed class HardwareSensorService : IDisposable
{
    private readonly Action<string>? _logger;
    private readonly object _lhmLock = new();
    private Computer? _computer;
    private readonly UpdateVisitor _visitor = new();
    private bool _lhmInitialized;
    private bool _pawnIoWarned;
    private ulong _prevIdleTime;
    private ulong _prevKernelTime;
    private ulong _prevUserTime;

    public bool IsPawnIoHealthy { get; private set; }
    public string SensorSourceSummary { get; private set; } = "Initializing...";

    public HardwareSensorService(Action<string>? logger = null)
    {
        _logger = logger;
        InitializeLibreHardwareMonitor();
    }

    private void InitializeLibreHardwareMonitor()
    {
        lock (_lhmLock)
        {
            try
            {
                _computer = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsStorageEnabled = true
                };
                _computer.Open();
                _computer.Accept(_visitor);
                _lhmInitialized = true;
            }
            catch (Exception ex)
            {
                _lhmInitialized = false;
                IsPawnIoHealthy = false;
                SensorSourceSummary = "Fallback (PawnIO unavailable)";
                if (!_pawnIoWarned)
                {
                    _pawnIoWarned = true;
                    _logger?.Invoke($"[WARNING] [Sensors] LibreHardwareMonitor initialization failed ({ex.Message}). Using OS/nvidia-smi fallbacks.");
                }
            }
        }
    }

    public CpuGpuSnapshot ReadCpuGpuVitals()
    {
        string cpuTemp = "N/A";
        string cpuLoad = "N/A";
        string cpuThrottle = "No";
        string gpuTemp = "N/A";
        string gpuPower = "N/A";
        string gpuClock = "N/A";
        string gpuVramUsed = "0";
        string gpuVramTotal = "0";

        if (_lhmInitialized && _computer != null)
        {
            lock (_lhmLock)
            {
                try
                {
                    _computer.Accept(_visitor);

                    float? cpuPkgTemp = null;
                    float? cpuMaxCoreTemp = null;
                    float? cpuTotalLoad = null;
                    bool throttling = false;

                    float? lhmGpuTemp = null;
                    float? lhmGpuPower = null;
                    float? lhmGpuClock = null;
                    float? lhmGpuVramUsed = null;
                    float? lhmGpuVramTotal = null;

                    foreach (var hw in _computer.Hardware)
                    {
                        if (hw.HardwareType == HardwareType.Cpu)
                        {
                            foreach (var sensor in hw.Sensors)
                            {
                                if (sensor.Value == null) continue;

                                if (sensor.SensorType == SensorType.Temperature)
                                {
                                    var name = sensor.Name ?? "";
                                    if (name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                                        name.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ||
                                        name.Contains("Tdie", StringComparison.OrdinalIgnoreCase))
                                    {
                                        cpuPkgTemp = sensor.Value.Value;
                                    }
                                    else if (name.Contains("Core Max", StringComparison.OrdinalIgnoreCase) ||
                                             name.Contains("Core Average", StringComparison.OrdinalIgnoreCase))
                                    {
                                        cpuMaxCoreTemp ??= sensor.Value.Value;
                                    }
                                    else if (cpuMaxCoreTemp == null || sensor.Value.Value > cpuMaxCoreTemp)
                                    {
                                        cpuMaxCoreTemp = sensor.Value.Value;
                                    }
                                }
                                else if (sensor.SensorType == SensorType.Load &&
                                         string.Equals(sensor.Name, "CPU Total", StringComparison.OrdinalIgnoreCase))
                                {
                                    cpuTotalLoad = sensor.Value.Value;
                                }
                                else if ((sensor.SensorType == SensorType.Factor || sensor.SensorType == SensorType.Data) &&
                                         (sensor.Name?.Contains("Throttl", StringComparison.OrdinalIgnoreCase) == true) &&
                                         sensor.Value.Value > 0.5f)
                                {
                                    throttling = true;
                                }
                            }
                        }
                        else if (hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
                        {
                            // Prefer discrete GPU over integrated if multiple exist
                            bool isDiscrete = hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd;
                            if (!isDiscrete && lhmGpuTemp != null) continue;

                            foreach (var sensor in hw.Sensors)
                            {
                                if (sensor.Value == null) continue;
                                var name = sensor.Name ?? "";

                                if (sensor.SensorType == SensorType.Temperature &&
                                    (name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase) || lhmGpuTemp == null))
                                {
                                    lhmGpuTemp = sensor.Value.Value;
                                }
                                else if (sensor.SensorType == SensorType.Power &&
                                         (name.Contains("GPU Package", StringComparison.OrdinalIgnoreCase) ||
                                          name.Contains("GPU Power", StringComparison.OrdinalIgnoreCase) ||
                                          lhmGpuPower == null))
                                {
                                    lhmGpuPower = sensor.Value.Value;
                                }
                                else if (sensor.SensorType == SensorType.Clock &&
                                         name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase))
                                {
                                    lhmGpuClock = sensor.Value.Value;
                                }
                                else if (sensor.SensorType == SensorType.SmallData)
                                {
                                    if (name.Contains("GPU Memory Used", StringComparison.OrdinalIgnoreCase))
                                        lhmGpuVramUsed = sensor.Value.Value;
                                    else if (name.Contains("GPU Memory Total", StringComparison.OrdinalIgnoreCase))
                                        lhmGpuVramTotal = sensor.Value.Value;
                                }
                            }
                        }
                    }

                    var resolvedCpuTemp = cpuPkgTemp ?? cpuMaxCoreTemp;
                    if (resolvedCpuTemp.HasValue)
                    {
                        cpuTemp = ((int)Math.Round(resolvedCpuTemp.Value)).ToString();
                        if (resolvedCpuTemp.Value >= 98f) throttling = true;
                        IsPawnIoHealthy = true;
                    }
                    else
                    {
                        IsPawnIoHealthy = false;
                        if (!_pawnIoWarned)
                        {
                            _pawnIoWarned = true;
                            _logger?.Invoke("[WARNING] [Sensors] CPU temperature sensor unavailable (PawnIO driver may not be installed).");
                        }
                    }

                    if (cpuTotalLoad.HasValue)
                        cpuLoad = ((int)Math.Round(cpuTotalLoad.Value)).ToString();

                    cpuThrottle = throttling ? "Yes" : "No";

                    if (lhmGpuTemp.HasValue) gpuTemp = ((int)Math.Round(lhmGpuTemp.Value)).ToString();
                    if (lhmGpuPower.HasValue) gpuPower = Math.Round(lhmGpuPower.Value, 2).ToString("F2");
                    if (lhmGpuClock.HasValue) gpuClock = ((int)Math.Round(lhmGpuClock.Value)).ToString();
                    if (lhmGpuVramUsed.HasValue) gpuVramUsed = ((int)Math.Round(lhmGpuVramUsed.Value)).ToString();
                    if (lhmGpuVramTotal.HasValue) gpuVramTotal = ((int)Math.Round(lhmGpuVramTotal.Value)).ToString();
                }
                catch (Exception ex)
                {
                    IsPawnIoHealthy = false;
                    _logger?.Invoke($"[WARNING] [Sensors] LibreHardwareMonitor read error: {ex.Message}");
                }
            }
        }

        // Native GetSystemTimes fallback for CPU Load if LHM didn't provide it
        if (cpuLoad == "N/A")
        {
            var nativeLoad = ReadNativeCpuLoadPercent();
            if (nativeLoad.HasValue) cpuLoad = nativeLoad.Value.ToString();
        }

        // nvidia-smi fallback if GPU telemetry is incomplete
        if (gpuTemp == "N/A" || gpuClock == "N/A" || gpuVramTotal == "0")
        {
            TryReadNvidiaSmiFallback(ref gpuTemp, ref gpuPower, ref gpuClock, ref gpuVramUsed, ref gpuVramTotal);
        }

        SensorSourceSummary = IsPawnIoHealthy
            ? "LHM + PawnIO + Win32 NVMe"
            : "Fallback (No PawnIO) + Win32 NVMe";

        return new CpuGpuSnapshot(
            cpuTemp,
            cpuLoad,
            cpuThrottle,
            gpuTemp,
            gpuPower,
            gpuClock,
            gpuVramUsed,
            gpuVramTotal,
            IsPawnIoHealthy,
            SensorSourceSummary);
    }

    public NvmeSmartSnapshot ReadNvmeSmart(int physicalDiskNumber)
    {
        // 1. Primary: Native Win32 IOCTL_STORAGE_QUERY_PROPERTY (stornvme.sys, zero external tools)
        if (TryReadNvmeSmartWin32(physicalDiskNumber, out var win32Snap))
        {
            return win32Snap;
        }

        // 2. Secondary: smartctl.exe if installed on edge PC
        if (TryReadSmartctl(physicalDiskNumber, out var smartctlSnap))
        {
            return smartctlSnap;
        }

        // 3. Tertiary: LibreHardwareMonitor storage sensors (SATA / non-NVMe fallback)
        if (TryReadLhmStorageFallback(physicalDiskNumber, out var lhmSnap))
        {
            return lhmSnap;
        }

        return new NvmeSmartSnapshot(35, 0, null, null, null, null, null, null, 100, "PASSED");
    }

    private int? ReadNativeCpuLoadPercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return null;

        ulong idleNow = ((ulong)(uint)idle.dwHighDateTime << 32) | (uint)idle.dwLowDateTime;
        ulong kernelNow = ((ulong)(uint)kernel.dwHighDateTime << 32) | (uint)kernel.dwLowDateTime;
        ulong userNow = ((ulong)(uint)user.dwHighDateTime << 32) | (uint)user.dwLowDateTime;

        if (_prevKernelTime == 0 && _prevUserTime == 0)
        {
            _prevIdleTime = idleNow;
            _prevKernelTime = kernelNow;
            _prevUserTime = userNow;
            return null;
        }

        ulong idleDiff = idleNow - _prevIdleTime;
        ulong totalDiff = (kernelNow - _prevKernelTime) + (userNow - _prevUserTime);

        _prevIdleTime = idleNow;
        _prevKernelTime = kernelNow;
        _prevUserTime = userNow;

        if (totalDiff == 0) return 0;
        var usage = (int)Math.Clamp(Math.Round((double)(totalDiff - idleDiff) * 100.0 / totalDiff), 0, 100);
        return usage;
    }

    private static void TryReadNvidiaSmiFallback(
        ref string gpuTemp,
        ref string gpuPower,
        ref string gpuClock,
        ref string gpuVramUsed,
        ref string gpuVramTotal)
    {
        try
        {
            var psi = new ProcessStartInfo("nvidia-smi",
                "--query-gpu=temperature.gpu,power.draw,clocks.current.graphics,memory.used,memory.total --format=csv,noheader,nounits")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) return;
            var output = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(1500);

            if (!string.IsNullOrWhiteSpace(output))
            {
                var line = output.Split('\n')[0];
                var parts = line.Split(',').Select(x => x.Trim()).ToArray();
                if (parts.Length >= 3)
                {
                    if (gpuTemp == "N/A") gpuTemp = parts[0];
                    if (gpuPower == "N/A") gpuPower = parts[1];
                    if (gpuClock == "N/A") gpuClock = parts[2];
                    if (parts.Length >= 5 && gpuVramTotal == "0")
                    {
                        gpuVramUsed = parts[3];
                        gpuVramTotal = parts[4];
                    }
                }
            }
        }
        catch { }
    }

    private static bool TryReadNvmeSmartWin32(int diskNumber, out NvmeSmartSnapshot snapshot)
    {
        snapshot = default!;
        try
        {
            var devicePath = $@"\\.\PhysicalDrive{diskNumber}";
            using var handle = CreateFile(
                devicePath,
                GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                return false;
            }

            const int nvmeHealthLogSize = 512;
            int specSize = Marshal.SizeOf<STORAGE_PROTOCOL_SPECIFIC_DATA>();
            int queryHeaderSize = Marshal.SizeOf<STORAGE_PROPERTY_QUERY_NVME>();
            int totalBufferSize = Math.Max(queryHeaderSize, 8 + specSize + nvmeHealthLogSize);

            var buffer = new byte[totalBufferSize];

            // Fill STORAGE_PROPERTY_QUERY + STORAGE_PROTOCOL_SPECIFIC_DATA
            var query = new STORAGE_PROPERTY_QUERY_NVME
            {
                PropertyId = 49, // StorageDeviceProtocolSpecificProperty
                QueryType = 0,   // PropertyStandardQuery
                ProtocolSpecific = new STORAGE_PROTOCOL_SPECIFIC_DATA
                {
                    ProtocolType = 3, // ProtocolTypeNvme
                    DataType = 2,     // NVMeDataTypeLogPage
                    ProtocolDataRequestValue = 0x02, // SMART / Health Information Log
                    ProtocolDataRequestSubValue = 0,
                    ProtocolDataOffset = (uint)specSize,
                    ProtocolDataLength = nvmeHealthLogSize,
                    FixedProtocolReturnData = 0,
                    ProtocolDataRequestSubValue2 = 0,
                    ProtocolDataRequestSubValue3 = 0,
                    ProtocolDataRequestSubValue4 = 0
                }
            };

            IntPtr ptr = Marshal.AllocHGlobal(totalBufferSize);
            try
            {
                Marshal.StructureToPtr(query, ptr, false);
                bool ok = DeviceIoControl(
                    handle,
                    IOCTL_STORAGE_QUERY_PROPERTY,
                    ptr,
                    (uint)queryHeaderSize,
                    ptr,
                    (uint)totalBufferSize,
                    out uint bytesReturned,
                    IntPtr.Zero);

                if (!ok || bytesReturned < 8 + specSize + 200)
                {
                    return false;
                }

                Marshal.Copy(ptr, buffer, 0, totalBufferSize);
                var descriptor = Marshal.PtrToStructure<STORAGE_PROTOCOL_DATA_DESCRIPTOR>(ptr);
                int dataStart = 8 + (int)descriptor.ProtocolSpecificData.ProtocolDataOffset;

                if (dataStart + 200 > buffer.Length)
                {
                    return false;
                }

                int criticalWarning = buffer[dataStart + 0];
                ushort tempKelvin = BitConverter.ToUInt16(buffer, dataStart + 1);
                int tempCelsius = tempKelvin > 200 ? tempKelvin - 273 : 35;
                int availableSpare = buffer[dataStart + 3];
                int percentageUsed = buffer[dataStart + 5];
                long unsafeShutdowns = (long)BitConverter.ToUInt64(buffer, dataStart + 144);
                long mediaErrors = (long)BitConverter.ToUInt64(buffer, dataStart + 160);
                long errorLogEntries = (long)BitConverter.ToUInt64(buffer, dataStart + 176);
                long warningTempTime = BitConverter.ToUInt32(buffer, dataStart + 192);
                long criticalTempTime = BitConverter.ToUInt32(buffer, dataStart + 196);

                string healthStatus = (criticalWarning == 0 && mediaErrors == 0) ? "PASSED" : "FAILED";

                snapshot = new NvmeSmartSnapshot(
                    tempCelsius,
                    Math.Clamp(percentageUsed, 0, 100),
                    criticalWarning,
                    mediaErrors,
                    errorLogEntries,
                    unsafeShutdowns,
                    warningTempTime,
                    criticalTempTime,
                    Math.Clamp(availableSpare, 0, 100),
                    healthStatus);
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadSmartctl(int diskNumber, out NvmeSmartSnapshot snapshot)
    {
        snapshot = default!;
        try
        {
            string[] candidates =
            [
                @"C:\Program Files\smartmontools\bin\smartctl.exe",
                @"C:\Program Files (x86)\smartmontools\bin\smartctl.exe",
                "smartctl.exe"
            ];

            var exe = candidates.FirstOrDefault(c => c == "smartctl.exe" || File.Exists(c));
            if (exe == null) return false;

            var psi = new ProcessStartInfo(exe, $"-a -j /dev/pd{diskNumber}")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var p = Process.Start(psi);
            if (p == null) return false;
            var json = p.StandardOutput.ReadToEnd();
            p.WaitForExit(2000);
            if (string.IsNullOrWhiteSpace(json)) return false;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            int temp = 35, pctUsed = 0, spare = 100;
            int? critWarn = null;
            long? mediaErr = null, errLogs = null, unsafeOff = null, warnTime = null, critTime = null;
            string health = "PASSED";

            if (root.TryGetProperty("smart_status", out var ss) && ss.TryGetProperty("passed", out var passedEl))
            {
                health = passedEl.GetBoolean() ? "PASSED" : "FAILED";
            }

            if (root.TryGetProperty("nvme_smart_health_information_log", out var nvme))
            {
                if (nvme.TryGetProperty("temperature", out var t)) temp = t.GetInt32();
                if (nvme.TryGetProperty("percentage_used", out var pu)) pctUsed = pu.GetInt32();
                if (nvme.TryGetProperty("critical_warning", out var cw)) critWarn = cw.GetInt32();
                if (nvme.TryGetProperty("media_errors", out var me)) mediaErr = me.GetInt64();
                if (nvme.TryGetProperty("num_err_log_entries", out var el)) errLogs = el.GetInt64();
                if (nvme.TryGetProperty("unsafe_shutdowns", out var us)) unsafeOff = us.GetInt64();
                if (nvme.TryGetProperty("warning_temp_time", out var wt)) warnTime = wt.GetInt64();
                if (nvme.TryGetProperty("critical_temp_time", out var ct)) critTime = ct.GetInt64();
                if (nvme.TryGetProperty("available_spare", out var av)) spare = av.GetInt32();

                snapshot = new NvmeSmartSnapshot(temp, pctUsed, critWarn, mediaErr, errLogs, unsafeOff, warnTime, critTime, spare, health);
                return true;
            }
        }
        catch { }
        return false;
    }

    private bool TryReadLhmStorageFallback(int diskNumber, out NvmeSmartSnapshot snapshot)
    {
        snapshot = default!;
        if (!_lhmInitialized || _computer == null) return false;

        lock (_lhmLock)
        {
            try
            {
                int storageIdx = 0;
                foreach (var hw in _computer.Hardware.Where(h => h.HardwareType == HardwareType.Storage))
                {
                    if (storageIdx == diskNumber)
                    {
                        int temp = 35;
                        int pctUsed = 0;
                        foreach (var s in hw.Sensors)
                        {
                            if (s.Value == null) continue;
                            if (s.SensorType == SensorType.Temperature)
                                temp = (int)Math.Round(s.Value.Value);
                            else if (s.SensorType == SensorType.Level && s.Name?.Contains("Used", StringComparison.OrdinalIgnoreCase) == true)
                                pctUsed = (int)Math.Round(s.Value.Value);
                        }
                        snapshot = new NvmeSmartSnapshot(temp, pctUsed, null, null, null, null, null, null, 100, "PASSED");
                        return true;
                    }
                    storageIdx++;
                }
            }
            catch { }
        }
        return false;
    }

    public void Dispose()
    {
        lock (_lhmLock)
        {
            try
            {
                _computer?.Close();
                _computer = null;
                _lhmInitialized = false;
            }
            catch { }
        }
    }

    private sealed class UpdateVisitor : IVisitor
    {
        public void VisitComputer(IComputer computer) => computer.Traverse(this);
        public void VisitHardware(IHardware hardware)
        {
            hardware.Update();
            foreach (var sub in hardware.SubHardware) sub.Accept(this);
        }
        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }

    #region Win32 P/Invoke
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;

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
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(
        out System.Runtime.InteropServices.ComTypes.FILETIME lpIdleTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME lpKernelTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME lpUserTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_PROTOCOL_SPECIFIC_DATA
    {
        public uint ProtocolType;
        public uint DataType;
        public uint ProtocolDataRequestValue;
        public uint ProtocolDataRequestSubValue;
        public uint ProtocolDataOffset;
        public uint ProtocolDataLength;
        public uint FixedProtocolReturnData;
        public uint ProtocolDataRequestSubValue2;
        public uint ProtocolDataRequestSubValue3;
        public uint ProtocolDataRequestSubValue4;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_PROPERTY_QUERY_NVME
    {
        public uint PropertyId;
        public uint QueryType;
        public STORAGE_PROTOCOL_SPECIFIC_DATA ProtocolSpecific;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_PROTOCOL_DATA_DESCRIPTOR
    {
        public uint Version;
        public uint Size;
        public STORAGE_PROTOCOL_SPECIFIC_DATA ProtocolSpecificData;
    }
    #endregion
}
