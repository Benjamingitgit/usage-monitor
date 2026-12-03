# Removes AI & Battery Usage Monitor (keeps your settings unless you pass -Settings).
param([switch]$Settings)
Get-Process AIBatteryUsageMonitor -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name AIBatteryUsageMonitor -ErrorAction SilentlyContinue
Remove-Item (Join-Path $env:LOCALAPPDATA 'Programs\AIBatteryUsageMonitor') -Recurse -Force -ErrorAction SilentlyContinue
if ($Settings) { Remove-Item (Join-Path $env:APPDATA 'AIBatteryUsageMonitor') -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host "AI & Battery Usage Monitor removed."
