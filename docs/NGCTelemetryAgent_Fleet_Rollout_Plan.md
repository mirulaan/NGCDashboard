# Fleet-Wide Rollout Plan: Zero-Touch Pull Migration via `Auto-Update-Runner.ps1`

## 1. Key Discovery: Existing `Auto-Update-Runner.ps1` Makes Rollout Effortless

Every production edge PC already has:
- Scheduled task **`NGC_Telemetry_Push`** (registered by `docs/Client/scriptTaskScheduler2.ps1`) running every **10 minutes** as the **Active Interactive User with `RunLevel Highest` (Administrator)**.
- `docs/Client/Auto-Update-Runner.ps1`, which automatically downloads `http://<ServerIP>/scripts/Push-Telemetry.ps1` and executes it inside that interactive admin session.

### Why This Beats SMB/WMI (`Deploy-AgentFleet.ps1`)
| Aspect | Push via `Deploy-AgentFleet.ps1` (SMB/WMI) | **Pull via `Auto-Update-Runner.ps1` (Recommended)** |
| :--- | :--- | :--- |
| **Network / Firewall** | Requires SMB (`445`), WMI/RPC, and remote admin creds | Uses existing HTTP port `80` (already working on every PC) |
| **Interactive Tray UI** | WMI launches in **Session 0** (invisible tray icon) | Runs in **Active User Interactive Session** with `RunLevel Highest` (visible tray + full PawnIO/NVMe access) |
| **Powered-Off PCs** | Fails; requires manual retry later | Auto-migrates within 10 minutes whenever the PC powers back on |
| **Wave Rollout (1 Line → All)** | Run script manually with IP lists per wave | Edit **1 JSON file** (`agent-rollout.json`) on the server |

---

## 2. Pre-Rollout Implementation Changes

Before starting Wave 1, apply these **4 targeted updates**:

### Change 1 — Add Server-Gated Migration Hook to `public/scripts/Push-Telemetry.ps1`
Add a lightweight, fail-safe migration check near the top of `public/scripts/Push-Telemetry.ps1` (right after `$ipAddress` and `PC_Info.xml` `Plant`/`Line`/`Tier1` are parsed):
1. Fetch `http://$ipAddress/scripts/agent-rollout.json` (3-second timeout; if missing, unreachable, or `"enabled": false`, skip immediately and continue normal `Push-Telemetry.ps1` execution).
2. Check if this PC matches the rollout gate:
   - `"mode": "all"` → all PCs match
   - `"mode": "allowlist"` → matches if `$plant` is in `plants` (when non-empty) AND (`$line` is in `lines` OR `$pcIp` is in `ips` OR `"$plant-$line-$tier1"` is in `nodes`)
3. If matched:
   - Download `http://$ipAddress/scripts/Bootstrap-NGCAgent.ps1` to `C:\Hardware\NGCTelemetryAgent\Bootstrap-NGCAgent.ps1` and execute it (`-ServerIp $ipAddress`).
   - If `Bootstrap-NGCAgent.ps1` exits `0` (meaning `NGCTelemetryAgent.exe` is verified running), exit `Push-Telemetry.ps1`.
   - If anything fails, **fall through** and run normal `Push-Telemetry.ps1` so telemetry never drops.

Example `public/scripts/agent-rollout.json` (defaults to disabled until you turn it on):
```json
{
  "enabled": false,
  "mode": "allowlist",
  "plants": ["9"],
  "lines": ["93"],
  "nodes": [],
  "ips": []
}
```

### Change 2 — Harden `public/scripts/Bootstrap-NGCAgent.ps1`
1. **Interactive Elevated Task Principal**: Replace `-User "NT AUTHORITY\SYSTEM"` with the exact active interactive user pattern from `scriptTaskScheduler2.ps1` (`New-ScheduledTaskPrincipal -UserId $activeUser -LogonType Interactive -RunLevel Highest`, falling back to `BUILTIN\Users` if running as `SYSTEM`).
2. **Pull Directly from `/scripts/update/NGCTelemetryAgent.exe` + SHA-256 Check**: Download `agent-manifest.json` + `NGCTelemetryAgent.exe` from `/scripts/update/` and verify SHA-256 before replacing (eliminates any risk of pulling a stale `.zip`).
3. **Safe Retirement Guard**: Only unregister `NGC_Telemetry_Push` / `Daily_Plant_Backup` and terminate `HWiNFO64` **after** confirming `NGCTelemetryAgent.exe` downloaded cleanly, verified SHA-256, and is actively running (`Get-Process -Name "NGCTelemetryAgent"`). Return non-zero exit code on failure so `Push-Telemetry.ps1` continues safely.
4. **Optional Silent PawnIO Install**: Keep silent install of `http://$ServerIp/scripts/PawnIO_setup.exe` if hosted on the server.

### Change 3 — Exclude Agent Folder from `DailyBackupService.cs`
Update `agent/NGCTelemetryAgent/Services/DailyBackupService.cs` to exclude `C:\Hardware\NGCTelemetryAgent` and `C:\Hardware\monitor` when staging `C:\Hardware` (prevents bloating daily backup zips by ~73 MB and avoids file locks on `agent.log`).

### Change 4 — Protect `agent-rollout.json` in `Update-NGCDashboard.ps1`
Ensure `scripts/Update-NGCDashboard.ps1` does not overwrite an existing `public\scripts\agent-rollout.json` on the server (exclude `agent-rollout.json` in Robocopy `/XF`, and only seed a default disabled file if absent).

---

## 3. Wave-by-Wave Rollout Execution

### Wave 0 — Server & Build Prep
1. Apply Changes 1–4 above, bump `VERSION` (e.g. `1.0.3`), and run `agent/Build-AgentPackage.ps1` on the build PC.
2. Copy `public/scripts/update/` to the server and run `Copy-ToServer.bat`.
3. Place the signed `PawnIO_setup.exe` into `C:\inetpub\wwwroot\NGCDashboard\public\scripts\PawnIO_setup.exe` (for CPU package temperature).
4. Run `scripts/Update-NGCDashboard.ps1` on the plant server.
5. Verify HTTP `200` on `/api/agent/version`, `/scripts/update/NGCTelemetryAgent.exe`, `/scripts/Bootstrap-NGCAgent.ps1`, and `/scripts/PawnIO_setup.exe`.

### Wave 1 — 1-Line Pilot (e.g. Line 93)
1. Edit `C:\inetpub\wwwroot\NGCDashboard\public\scripts\agent-rollout.json` on the server:
   ```json
   {
     "enabled": true,
     "mode": "allowlist",
     "plants": ["9"],
     "lines": ["93"],
     "nodes": [],
     "ips": []
   }
   ```
2. Wait **≤ 10 minutes**: `Auto-Update-Runner.ps1` on Line 93 L & R pulls the updated `Push-Telemetry.ps1`, sees it matches `lines: ["93"]`, runs `Bootstrap-NGCAgent.ps1`, launches WPF `NGCTelemetryAgent` in the operator's tray, and retires `NGC_Telemetry_Push` & `Daily_Plant_Backup`.
3. **24-Hour Sign-Off Checklist**:
   - [ ] Line 93 L & R show `ONLINE` with `v1.0.3` pill on Fleet Dashboard.
   - [ ] CPU Temp (PawnIO), GPU, NVMe SMART, and Vision/AI versions match reality.
   - [ ] System tray icon is visible and opens the WPF Monitoring Console cleanly.
   - [ ] Scheduled 18:00 Daily Backup succeeds and uploads `<Line><Side>.zip` without `NGCTelemetryAgent.exe`.
   - [ ] Per-node **Force Update** and manual **Check for Updates** verified.

### Wave 2 — Canary Wave (2–3 Lines)
Add 2–3 more lines to `agent-rollout.json` (e.g. `"lines": ["93", "94", "95"]`) during a low-activity window. Verify all 4–6 new PCs appear with `v1.0.3` within 10 minutes and run stably for 1–2 hours.

### Wave 3 — Full Plant Rollout (All Lines)
Switch `agent-rollout.json` to:
```json
{
  "enabled": true,
  "mode": "all",
  "plants": [],
  "lines": [],
  "nodes": [],
  "ips": []
}
```
- Every online PC migrates automatically within **10 minutes**.
- Any powered-off PC migrates automatically within **10 minutes** of booting up.
- Monitor Fleet Dashboard: any PC still lacking the `v1.0.3` badge is either offline or hasn't migrated yet (check `C:\Hardware\NGCTelemetryAgent\bootstrap.log` on that PC if needed).

### Ongoing Updates After Full Migration
Once all PCs run `NGCTelemetryAgent`, future updates are 100% handled by the built-in self-updater:
1. Build on build PC → copy `update/` → run `Copy-ToServer.bat`.
2. Test **Force Update** on 1 node → then click **Force Update Plant X** (or **Global** in `/settings`).

---

## 4. Instant Pause / Rollback
- **Pause Rollout Instantly**: Set `"enabled": false` in `agent-rollout.json` on the server — no further PCs will migrate.
- **Rollback a Single PC**: Stop `NGCTelemetryAgent.exe`, disable `NGC_Telemetry_Agent`, and re-run `scriptTaskScheduler2.ps1` (re-enables `NGC_Telemetry_Push` using `Auto-Update-Runner.ps1`). Zero server changes needed.
