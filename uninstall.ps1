# Removes Usage Monitor (keeps your settings unless you pass -Settings).
param([switch]$Settings)
Get-Process UsageMonitor -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name UsageMonitor -ErrorAction SilentlyContinue
Remove-Item (Join-Path $env:LOCALAPPDATA 'Programs\UsageMonitor') -Recurse -Force -ErrorAction SilentlyContinue
foreach ($folder in 'Desktop', 'Programs') { Remove-Item (Join-Path ([Environment]::GetFolderPath($folder)) 'Usage Monitor.lnk') -ErrorAction SilentlyContinue }
if ($Settings) { Remove-Item (Join-Path $env:APPDATA 'UsageMonitor') -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host "Usage Monitor removed."
