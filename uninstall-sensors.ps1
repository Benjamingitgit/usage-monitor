# Removes the CPU temperature helper. Run from an administrator PowerShell.
#Requires -RunAsAdministrator
Stop-ScheduledTask -TaskName UsageMonitorSensor -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName UsageMonitorSensor -Confirm:$false -ErrorAction SilentlyContinue
Get-Process UsageMonitorSensor -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1
Remove-Item (Join-Path $env:ProgramFiles 'UsageMonitorSensor') -Recurse -Force -ErrorAction SilentlyContinue
Write-Host 'Sensor helper removed. The PawnIO driver is shared with other tools; to remove it too, uninstall "PawnIO" in Settings > Apps.'
