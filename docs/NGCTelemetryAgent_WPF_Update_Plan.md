# NGC Telemetry Agent — WPF Rebuild & Software Update Plan

## 1. Objective

Rebuild `NGCTelemetryAgent` using **WPF (.NET 9, C# 13, MVVM)** styled to match the **NGC Dashboard** web UI (clean, professional light-slate look), consolidate hardware sensors with **`LibreHardwareMonitorLib` 0.9.6 (PawnIO)** + **native Win32 NVMe SMART** (eliminating `HWiNFO64` and `smartctl` dependencies), and add a complete **air-gapped software update system** supporting:

1. **Server-Side Force Update** (fleet-wide, per-plant, or per-node trigger from the Laravel dashboard).
2. **Software-Side Manual Update** ("Check for Updates" & "Install Update" from the WPF app and system tray).

---

## 2. Architecture & Design Decisions

### 2.1 WPF Architecture & Packaging
- **Framework**: `.NET 9.0` (`net9.0-windows`, `win-x64`), `<UseWPF>true</UseWPF>`, self-contained single-file executable.
- **System Tray**: Enable `<UseWindowsForms>true</UseWindowsForms>` solely for a thin, isolated `TrayIconService` wrapping `System.Windows.Forms.NotifyIcon` (no extra tray NuGet packages).
- **Hardware Monitoring (`LibreHardwareMonitorLib` 0.9.6 + PawnIO)**:
  - Uses `<PackageReference Include="LibreHardwareMonitorLib" Version="0.9.6" />` (`.NET 9` + signed **PawnIO** driver support; avoids WinRing0 Windows Defender false positives).
  - Supports offline builds via an optional local NuGet folder (`agent/packages/`) automatically detected by `Build-AgentPackage.ps1` (`--source`) when building on an air-gapped plant server.
  - Runs as Administrator (via `app.manifest` / Task Scheduler `/RL HIGHEST`) so PawnIO and NVMe IOCTLs have full hardware access.
- **Single-Instance Guard**: Named `Mutex` + inter-process `EventWaitHandle` so relaunching `NGCTelemetryAgent.exe` focuses the existing window instead of launching a duplicate daemon.
- **Single Source of Version Truth**: Assembly `<Version>` stamped from the root `VERSION` file by `Build-AgentPackage.ps1` and read at runtime via `Assembly.GetExecutingAssembly()`.

### 2.2 Clean Dashboard-Matched WPF UI (Light Slate Theme)
Styled directly after `fleet.blade.php` and `node.blade.php` — crisp, professional, zero animations or heavy gradients:
- **Palette**: `#F8FAFC` window canvas, `#FFFFFF` rounded cards with `1px #E2E8F0` borders, `#0F172A` / `#475569` / `#64748B` Slate typography, `#4F46E5` Indigo primary actions, and Emerald (`#059669`), Amber (`#D97706`), Rose (`#E11D48`) status pills.
- **Compact Header Bar**: Station identity (`Plant | Line | Side | IP`), Agent Version pill, Online/Service status pill, and an inline notification bar only when a software update is available or being installed.
- **4 Focused Tabs**:
  1. **Overview & Hardware**: Top metric cards (CPU Package Temp / Load / Throttling, GPU Temp / Power / Clock / VRAM, Telemetry Dispatch Status + **Push Now** button) and a `DataGrid` of NVMe/Fixed SSDs (Drive, Model, Wear %, Temp, Free/Total GB, Spare %, Critical Warning, Media Errors, Unsafe Shutdowns, Health).
  2. **Vision & Versions**: Two-column tables for Active SKU Mode, Accusys HAIVIs AI models, and inspection binary versions (`solw`, `MiddleWare`, `DIMR`, `IOC.bas`) + **Refresh Audit** button.
  3. **Backup, Settings & Updates**:
     - *Daily Backup Card*: Scheduled time, last backup timestamp/size/status, **Run Backup Now** button.
     - *Software Update Card*: Installed version, server latest version, policy status, download/install progress bar, **Check for Updates** and **Install Update** buttons.
     - *Configuration Form*: `ServerUrl`, `PushIntervalSeconds`, `BackupScheduleTime`, SFTP host/port/user/pass, `AutoStart` (syncs Task Scheduler on save), `StartMinimized`, **Save Settings** button.
  4. **Logs**: Bounded (last 500 entries) read-only monospace log box with **Copy** and **Clear** buttons.
- **Compact Footer**: Last push status (`ServerUrl`, timestamp or error), PawnIO/sensor health indicator, and agent uptime.

### 2.3 Hardware Sensors & Production Parity
- **CPU Temp, Load & Throttling (`LibreHardwareMonitorLib` 0.9.6)**:
  - Persistent `Computer` instance (`IsCpuEnabled = true`, `IsGpuEnabled = true`, `IsStorageEnabled = true`) updated via visitor pattern (`UpdateVisitor`).
  - Reads CPU Package Temperature (with Core Max / Tctl/Tdie fallback), CPU Total Load %, and Thermal Throttling flags.
  - If PawnIO is not yet installed on a PC, degrades gracefully (logs a warning, falls back to native `GetSystemTimes` for CPU Load and `N/A` for CPU temp instead of crashing or returning fake values).
- **NVMe SMART Health (Native Win32 IOCTL — No `smartctl` Required)**:
  - Queries Windows' built-in `stornvme.sys` via `DeviceIoControl` (`IOCTL_STORAGE_QUERY_PROPERTY` -> `StorageDeviceProtocolSpecificProperty` -> `ProtocolTypeNvme`, Log Page `0x02`) to read the 512-byte NVMe Health Log (`CriticalWarning`, `Temperature`, `AvailableSpare`, `PercentageUsed`, `UnsafeShutdowns`, `MediaErrors`, `NumErrLogEntries`, `WarningTempTime`, `CriticalTempTime`).
  - Automatic fallback to `smartctl.exe` (if installed) or `LibreHardwareMonitorLib` storage sensors for non-NVMe/SATA drives.
- **GPU Telemetry**:
  - Reads GPU Temp, Power (W), Core Clock (MHz), and VRAM Used/Total MB via `LibreHardwareMonitorLib` with `nvidia-smi.exe` fallback.
- **Vision Config & Binary Paths (Matching `Push-Telemetry.ps1`)**:
  - Parses `C:\Accusys\HAIVIs\appsettings.json` (`skuType.skuMode`, `skuType.color...`, `skuType.black...`) with fallback to `C:\Accusys\vmaimodel.txt` (and legacy flat `SkuMode`/`Models` JSON).
  - Checks `Push-Telemetry.ps1` production paths first (`C:\Accusys\Accusys_MiddleWare\Accusys_MiddleWare.exe`, `C:\Accusys\DIMR_Engine\DIMR_Engine.exe`, `C:\Hardware\IOC.bas`, `C:\Accusys\Accusys_MiddleWare\*.solw`) with fallback to `C:\Accusys\MiddleWare` / `C:\Program1`, formatted as `dd/MM/yyyy`.
- **Daily Backup**: Preserves CPU-throttled (`Idle` priority, single-core affinity) Robocopy (`C:\Accusys` excluding `HAIVIs\log`, `C:\Hardware`, `C:\Program1`) + Zip + WinSCP SFTP upload + cleanup, and exposes `IsRunning` so updates never interrupt an active backup.

---

## 3. How the Software Update System Works

### Step 0: Server Prepares the Update Package
Whenever the agent is updated and `VERSION` is bumped (e.g., `1.0.2` → `1.1.0`), running `agent/Build-AgentPackage.ps1` on the Plant Server compiles `NGCTelemetryAgent.exe` into `public/scripts/` and `public/scripts/update/NGCTelemetryAgent.exe`, and generates `public/scripts/update/agent-manifest.json` containing:
- `version`
- `sha256`
- `size_bytes`
- `built_at`

### Mode 1: Server-Side Force Update (Automatic)
1. In the **NGC Dashboard** web UI (**Settings** for All / a whole Plant, or on a specific **Node** page for one PC), an authenticated admin clicks **Force Update**.
2. Laravel stores a policy in `agent_update_policies` with `force_update = true` and a unique `force_nonce` (a unique ID for that trigger).
3. Every edge PC calls `POST /api/system-status` every 5 minutes. In the `200 OK` response, the server includes an `update` block:
   ```json
   "update": {
     "latest_version": "1.1.0",
     "force_update": true,
     "force_nonce": "a8f3c2...",
     "download_url": "/scripts/update/NGCTelemetryAgent.exe",
     "sha256": "..."
   }
   ```
4. When the agent sees `force_update: true` (and hasn't already applied that `force_nonce`), it automatically downloads and installs the update.

### Mode 2: Software-Side Manual Update (From the Edge PC)
1. An operator on the edge PC opens the **Backup, Settings & Updates** tab (or right-clicks **System Tray → Check for Updates**).
2. The agent calls `GET /api/agent/version?plant=...&line=...&side=...&current_version=...`.
3. The UI displays **Installed Version** vs. **Server Latest Version**.
4. If an update is available, the operator clicks **Install Update** (with a live download progress bar).

### Step 3: Safe Self-Replacement on Windows (Atomic Swap + Rollback)
Because Windows locks a running `.exe`, `AgentUpdateService` performs a safe 5-step swap:

1. **Backup Deferral**: If `DailyBackupService.IsRunning` is `true`, the update waits until the backup finishes before swapping.
2. **Download & SHA-256 Verification**: Downloads the binary to `updates\NGCTelemetryAgent.new.exe` and verifies its SHA-256 hash against the server manifest. On mismatch, it aborts and deletes the staged file.
3. **Hand Off to Detached Swapper**: Writes `updates\apply_update.cmd`, launches it detached, closes `LibreHardwareMonitor` (`Computer.Close()`), releases the single-instance mutex, disposes the tray icon, and exits cleanly.
4. **Atomic Swap + Rollback**:
   - Waits for the old agent PID to exit.
   - Renames `NGCTelemetryAgent.exe` → `NGCTelemetryAgent.exe.bak`.
   - Moves `NGCTelemetryAgent.new.exe` → `NGCTelemetryAgent.exe`.
   - Launches the new `NGCTelemetryAgent.exe` (preserving `--minimized` if applicable).
   - If launch fails, automatically restores `.bak`.
5. **Loop Prevention & Confirmation**:
   - On startup, the new agent records the applied `force_nonce` in `update_state.json` (and caps retries at 3 per nonce on failure) so it never enters an infinite update loop.
   - Cleans up `.bak` and `updates\`, then immediately pushes telemetry reporting the new `Agent.Version` to the dashboard.

```mermaid
sequenceDiagram
    participant Admin as Admin (Web UI)
    participant Server as NGC Dashboard (Laravel)
    participant Agent as WPF NGCTelemetryAgent
    participant Swap as Detached Updater Script

    Admin->>Server: Click "Force Update" (Fleet/Plant or Node)
    Server->>Server: Save policy (force_update=true, force_nonce)

    Note over Agent,Server: Flow A: Server-Side Force Update (Automatic)
    Agent->>Server: POST /api/system-status (every 5 min)
    Server-->>Agent: 200 OK + update { latest_version, force_update, force_nonce, sha256, download_url }

    Note over Agent,Server: Flow B: Software-Side Manual Update
    Agent->>Server: GET /api/agent/version?plant=9&line=93&side=L&current_version=1.0.2
    Server-->>Agent: JSON manifest + policy

    Agent->>Agent: Wait if DailyBackup is running
    Agent->>Server: GET /scripts/update/NGCTelemetryAgent.exe
    Agent->>Agent: Verify SHA-256 & non-zero size
    Agent->>Swap: Launch detached apply_update.cmd (PID, currentExe, newExe, args)
    Agent->>Agent: Close HardwareMonitor, release mutex, dispose tray, exit
    Swap->>Swap: Wait for PID exit, backup .exe -> .bak, move .new -> .exe
    Swap->>Agent: Relaunch updated NGCTelemetryAgent.exe (rollback .bak on failure)
    Agent->>Server: POST /api/system-status (reports new Agent.Version)
```

---

## 4. Proposed File Changes

### Server-Side (Laravel)
- `[NEW]` `database/migrations/2026_12_04_000000_create_agent_update_policies_table.php`
- `[NEW]` `app/Models/AgentUpdatePolicy.php`
- `[NEW]` `app/Services/AgentUpdateService.php`
- `[NEW]` `app/Http/Controllers/AgentUpdateController.php`
- `[MODIFY]` `routes/api.php`, `routes/web.php`
- `[MODIFY]` `app/Http/Controllers/DashboardController.php`
- `[MODIFY]` `resources/views/settings.blade.php`, `resources/views/fleet.blade.php`, `resources/views/node.blade.php`

### Edge Agent (WPF .NET 9)
- `[MODIFY]` `agent/NGCTelemetryAgent/NGCTelemetryAgent.csproj`
- `[DELETE]` `agent/NGCTelemetryAgent/Program.cs`, `UI/MainWindowForm.cs`, `UI/TrayApplicationContext.cs`
- `[NEW]` `agent/NGCTelemetryAgent/app.manifest`, `App.xaml`, `App.xaml.cs`
- `[NEW / MODIFY]` `Models/` (`AgentConfig.cs`, `TelemetryPayload.cs`, `BackupStatus.cs`, `UpdateManifest.cs`)
- `[NEW / MODIFY]` `Services/` (`ConfigService.cs`, `LogService.cs`, `HardwareSensorService.cs`, `TelemetryCollectorService.cs`, `TelemetryDispatcherService.cs`, `DailyBackupService.cs`, `TaskSchedulerManager.cs`, `AgentUpdateService.cs`, `TrayIconService.cs`)
- `[NEW]` `ViewModels/` (`ViewModelBase.cs`, `RelayCommand.cs`, `MainViewModel.cs`)
- `[NEW]` `Views/` (`MainWindow.xaml`, `MainWindow.xaml.cs`)

### Build & Rollout Scripts
- `[MODIFY]` `agent/Build-AgentPackage.ps1` (version stamping, offline `agent/packages/` NuGet source support, outputs `public/scripts/update/NGCTelemetryAgent.exe` + `public/scripts/update/agent-manifest.json`)
- `[MODIFY]` `public/scripts/Bootstrap-NGCAgent.ps1` (stop running agent before replace, optional silent `PawnIO_setup.exe`, `--minimized` task alignment)
- `[MODIFY]` `scripts/Deploy-AgentFleet.ps1` (delegate binary pull to `Bootstrap-NGCAgent.ps1` instead of SMB overwrite on locked `.exe`)

---

## 5. Verification Plan

1. **Automated Backend Tests (`php artisan test`)**:
   - New `tests/Feature/AgentUpdateTest.php` covering `GET /api/agent/version` (`node` > `plant` > `global` precedence), `POST /api/system-status` `update` payload, and authenticated `POST /agent/force-update` / `POST /agent/cancel-force-update`.
   - Full existing Pest test suite (`TargetIpCaptureTest`, `NvmeSmartTelemetryTest`, `FleetPlantTest`, `NodeReportExportTest`).
2. **Windows Build & Pilot Verification**:
   - Run `.\agent\Build-AgentPackage.ps1` on Windows -> verify `.exe`, `.zip`, and `agent-manifest.json` (with SHA-256).
   - Install signed PawnIO driver on pilot edge PC and launch `NGCTelemetryAgent.exe` -> verify Dashboard-matched WPF UI, real CPU/GPU/NVMe/Vision readings, tray minimization, and single-instance focus.
   - Test **Software-Side Manual Update** and **Server-Side Force Update** end-to-end.
