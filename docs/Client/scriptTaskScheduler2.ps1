Copy-Item -Path ".\Auto-Update-Runner.ps1" -Destination "C:\Hardware\" -Force; & "C:\Hardware\Auto-Update-Runner.ps1"

# Get the currently logged-in user who is running this setup script
$activeUser = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name

# 1. Define what the task will execute (The Bootstrapper, completely hidden)
$action = New-ScheduledTaskAction -Execute "powershell.exe" -Argument "-WindowStyle Hidden -NoProfile -ExecutionPolicy Bypass -File `"C:\Hardware\Auto-Update-Runner.ps1`""

# 2. Define the trigger (Run immediately, then repeat every 10 minutes indefinitely)
$trigger = New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 10)

# 3. Define the security context (Run as the Active User with Highest privileges so HKCU matches)
$principal = New-ScheduledTaskPrincipal -UserId $activeUser -LogonType Interactive -RunLevel Highest

# 4. Define background settings (Keep running on battery, ignore multiple instances)
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew

# 5. Register the task in Windows
Register-ScheduledTask -TaskName "NGC_Telemetry_Push" -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force

Write-Host "Task 'NGC_Telemetry_Push' created successfully for user: $activeUser!" -ForegroundColor Green