# Network Device Status Monitoring — Design & Implementation Plan

## 1. Overview & Scope

Add active Layer-3 network device reachability monitoring to `NGCTelemetryAgent` and `NGCDashboard`, based on the fixed topology defined in [`docs/network_configuration.md`](./network_configuration.md) (**20 active targets initially**, with the 7 **Eth4 (POE Switch)** thermal cameras disabled by default so they can be re-enabled later).

### In Scope
- **C# Agent (`agent/NGCTelemetryAgent`)**: Parallel ICMP ping probe for all enabled targets (19 fixed devices + peer Left/Right PC = **20 active targets**; **Eth4 (POE Switch)** disabled behind a simple toggle for easy re-enabling later), included in the telemetry JSON payload.
- **C# Agent Local UI (`Views/MainWindow.xaml` & `ViewModels/MainViewModel.cs`)**: New **Network Devices** tab grouped by interface with live Online/Offline indicators and a dedicated **Ping Now** refresh button.
- **Laravel Backend (`DashboardController`, `TelemetryLog`, migration)**: Store per-push device status history in a nullable JSON column on `telemetry_logs` and cache the latest snapshot in `plant_matrix`.
- **Node Profile UI (`resources/views/node.blade.php`)**: Header summary badge (e.g., `Devices: 20/20`, automatically scaling to `27/27` when Eth4 POE Switch is enabled) + grouped device modal/drawer + clickable `Devices` column in **Recent History** to inspect historical snapshots (preserving the strict 1-page no-scroll layout).

### Out of Scope
- Fleet Dashboard (`resources/views/fleet.blade.php`) — unchanged.
- Excel Report export (`app/Services/NodeReportExcelService.php`) — unchanged.
- Legacy PowerShell push script (`public/scripts/Push-Telemetry.ps1`) — unchanged.

---

## 2. Target Topology (20 Active / 7 Disabled Initially)

Identical across all Plants (7, 8, 9), Lines, and Sides (hardcoded in the C# agent; no per-PC config override required).

> **Eth4 (POE Switch) Toggle:** The 7 `Thermal_01`–`Thermal_07` targets (`10.10.2.11–17`) remain defined in the agent's topology list but are **disabled initially** via `"EnableEth4PoeSwitch": false` in `config.json` (`AgentConfig.cs`) and a checkbox on the Agent's **Network Devices** tab. Toggling it to `true` (via UI or `config.json`) immediately enables probing and automatically surfaces them in both the Agent UI and Dashboard UI without rebuilding or changing Laravel.

| Interface | Group | Device Name | IP Address | Status | Notes |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **Eth1 (10gtek)** | PRE | `PRE_TOP` | `10.10.1.21` | Active | GigE |
| **Eth1 (10gtek)** | PRE | `PRE_BTM` | `10.10.1.22` | Active | GigE |
| **Eth1 (10gtek)** | PRE | `PRE_LIC` | `10.10.1.23` | Active | GigE |
| **Eth1 (10gtek)** | POST_TOP | `POST_TOP_01` | `10.10.1.31` | Active | GigE |
| **Eth1 (10gtek)** | POST_TOP | `POST_TOP_02` | `10.10.1.32` | Active | GigE |
| **Eth1 (10gtek)** | POST_TOP | `POST_LIC_TOP` | `10.10.1.33` | Active | GigE |
| **Eth1 (10gtek)** | POST_BTM | `POST_BTM_01` | `10.10.1.41` | Active | GigE |
| **Eth1 (10gtek)** | POST_BTM | `POST_BTM_02` | `10.10.1.42` | Active | GigE |
| **Eth1 (10gtek)** | POST_BTM | `POST_LIC_BTM` | `10.10.1.43` | Active | GigE |
| **Eth1 (10gtek)** | GSS | `GSS_TOP` | `10.10.1.51` | Active | GigE |
| **Eth1 (10gtek)** | GSS | `GSS_BTM` | `10.10.1.52` | Active | GigE |
| **Eth1 (10gtek)** | GSS | `GSS_LIC` | `10.10.1.53` | Active | GigE |
| **Eth1 (10gtek)** | FV | `FV_TOP` | `10.10.1.61` | Active | GigE |
| **Eth1 (10gtek)** | FV | `FV_BTM` | `10.10.1.62` | Active | GigE |
| **Eth1 (10gtek)** | FV | `FV_LIC` | `10.10.1.63` | Active | GigE |
| **Eth4 (POE Switch)** | Thermal | `Thermal_01` | `10.10.2.11` | **Disabled (enable later)** | 100Mbps |
| **Eth4 (POE Switch)** | Thermal | `Thermal_02` | `10.10.2.12` | **Disabled (enable later)** | 100Mbps |
| **Eth4 (POE Switch)** | Thermal | `Thermal_03` | `10.10.2.13` | **Disabled (enable later)** | 100Mbps |
| **Eth4 (POE Switch)** | Thermal | `Thermal_04` | `10.10.2.14` | **Disabled (enable later)** | 100Mbps |
| **Eth4 (POE Switch)** | Thermal | `Thermal_05` | `10.10.2.15` | **Disabled (enable later)** | 100Mbps |
| **Eth4 (POE Switch)** | Thermal | `Thermal_06` | `10.10.2.16` | **Disabled (enable later)** | 100Mbps |
| **Eth4 (POE Switch)** | Thermal | `Thermal_07` | `10.10.2.17` | **Disabled (enable later)** | 100Mbps |
| **Eth4 (Alias)** | Alias | `ID_reader` | `192.168.200.10` | Active | 100Mbps |
| **Eth4 (Alias)** | Peer PC | `Right_PC` *or* `Left_PC` | `192.168.200.2` *or* `192.168.200.1` | Active | Dynamic peer target (see below) |
| **Eth3** | IO | `IO_Top` | `10.10.4.10` | Active | GigE |
| **Eth3** | IO | `IO_Btm` | `10.10.4.20` | Active | GigE |
| **Eth3** | IO | `IO_LED_Array` | `10.10.4.30` | Active | GigE |

### Left ↔ Right Peer Detection Rule (Eth4 Alias)
1. Inspect local IPv4 addresses across active NICs:
   - If local PC owns `192.168.200.1` (Left PC) → target **`Right_PC`** (`192.168.200.2`).
   - If local PC owns `192.168.200.2` (Right PC) → target **`Left_PC`** (`192.168.200.1`).
2. Fallback (if the Eth4 alias IP is missing/unplugged):
   - Use `PC_Info.xml` `Tier1`: `L` → target `Right_PC` (`192.168.200.2`); `R` → target `Left_PC` (`192.168.200.1`).
3. Never ping the PC's own IP (loopback would falsely report Online even if the cable is disconnected).

> **Windows Firewall Prerequisite (Left ↔ Right PC Ping):**  
> Windows Defender Firewall blocks inbound ICMPv4 Echo Request by default on Public/Unidentified networks. Ensure both Left and Right PCs allow inbound ICMPv4 on `192.168.200.0/24`:
> ```powershell
> New-NetFirewallRule -DisplayName "Allow Eth4 Peer Ping" -Direction Inbound -Protocol ICMPv4 -IcmpType 8 -RemoteAddress 192.168.200.0/24 -Action Allow
> ```

---

## 3. Probing Specification (`NGCTelemetryAgent`)

- **Method:** Parallel ICMP Echo (`System.Net.NetworkInformation.Ping.SendPingAsync`), `Task.WhenAll` across all enabled targets (20 active; 27 when `IncludeEth4PoeSwitch = true`).
- **Attempts / Timeout:** 1 attempt per target, `500 ms` timeout (~500 ms total wall time).
- **Recorded Result:** Boolean `Online` (`reply.Status == IPStatus.Success`), no latency or ARP fallback.
- **Execution:**
  - Automatically collected during each telemetry push (`TelemetryCollectorService.Collect`).
  - Triggerable on demand via the **Ping Now** button on the Agent UI's **Network Devices** tab (async, non-blocking).

### JSON Payload Schema (`POST /api/system-status`)

Add `Network_Devices` to `TelemetryPayload`:

```json
{
  "Network_Devices": [
    {
      "Interface": "Eth1 (10gtek)",
      "Group": "PRE",
      "Name": "PRE_TOP",
      "Ip": "10.10.1.21",
      "Online": true
    },
    {
      "Interface": "Eth4 (Alias)",
      "Group": "Peer PC",
      "Name": "Right_PC",
      "Ip": "192.168.200.2",
      "Online": false
    }
  ]
}
```

---

## 4. Backend & Database Changes (`NGCDashboard`)

### Database Migration
- Add nullable `json('network_devices')` column to `telemetry_logs`.
- Update `App\Models\TelemetryLog`:
  - Add `'network_devices'` to `$fillable`.
  - Add `'network_devices' => 'array'` to `$casts`.

### Controller Updates (`app/Http/Controllers/DashboardController.php`)
- **`store()`**:
  - Validate `'Network_Devices' => 'nullable|array'` and item fields (`Interface`, `Group`, `Name`, `Ip`, `Online`).
  - Backward compatible: older agents omitting `Network_Devices` continue working with `null`.
  - Persist `$validated['Network_Devices'] ?? null` to `telemetry_logs.network_devices`.
  - Store in `plant_matrix` cache as part of `$validated`.
- **`resolveNodeData()`**:
  - When rebuilding node data from the latest `TelemetryLog` on a cache miss, restore `'Network_Devices' => $latestLog->network_devices`.

---

## 5. UI Changes

### Node Profile (`resources/views/node.blade.php`)
Preserves the strict 1-page no-scroll viewport layout:
1. **Header Badge** (next to ONLINE/OFFLINE & IP badges):
   - Displays `Devices: X/Y` dynamically from the reported list (e.g., `Devices: 20/20` while Eth4 POE Switch is disabled, `Devices: 27/27` once enabled).
   - Color coding:
     - Emerald: all online (`X == Y`).
     - Rose (pulsing dot): 1 or more devices offline (`X < Y`).
     - Slate (`Devices: -`): no device telemetry reported yet (legacy agent).
   - Clicking opens the **Network Devices Modal**.
2. **Network Devices Modal**:
   - Displays timestamp / snapshot label (e.g., `Latest` or `2026-12-06 22:15`).
   - Summary bar (`Online`, `Offline`, `Total`).
   - Devices grouped dynamically by interface (`Eth1 (10gtek)`, `Eth4 (Alias)`, `Eth3`, plus `Eth4 (POE Switch)` automatically whenever present in the payload), showing Device Name, IP, and Online/Offline pill.
   - Supports Escape key and backdrop click to close.
3. **Recent History Table**:
   - Add a compact 4th column: **Devices** (e.g., `20/20` green pill, `18/20` rose pill, or `-` if null).
   - Clicking a row's badge opens the same **Network Devices Modal** populated with that historical log's `network_devices` snapshot and timestamp.

### Agent Windows UI (`agent/NGCTelemetryAgent/Views/MainWindow.xaml` & `ViewModels/MainViewModel.cs`)
- Add a new **Network Devices** tab.
- Top bar: Online/Offline summary pills, Last Checked timestamp, **`Monitor Eth4 (POE Switch)`** checkbox, and **`Ping Now`** refresh button.
- Body: scrollable grouped cards for active interfaces (`Eth1 (10gtek)`, `Eth4 (Alias)`, `Eth3`, plus `Eth4 (POE Switch)` once enabled) showing each target's Name, IP, and green/red Online/Offline status pill.

---

## 6. Verification Checklist

- [ ] **Laravel Feature Tests (Pest):**
  - `POST /api/system-status` with `Network_Devices` persists JSON to `telemetry_logs` and populates `plant_matrix` cache.
  - Legacy payload without `Network_Devices` succeeds cleanly (`network_devices = null`).
  - Cache-miss fallback in `node.show` restores `Network_Devices` from `telemetry_logs`.
  - `node.blade.php` renders the header badge, modal payload, and Recent History `Devices` column.
- [ ] **C# Agent Build & Verification:**
  - `dotnet build` passes cleanly for `NGCTelemetryAgent`.
  - Verify parallel ping completes in ~500 ms and does not block the WinForms UI thread.
  - Verify live test on both a Left PC (`192.168.200.1`) and a Right PC (`192.168.200.2`) confirms peer detection and ICMP replies across all 20 active targets (and verify toggling `IncludeEth4PoeSwitch = true` cleanly enables the 7 thermal targets).
