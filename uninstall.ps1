# Removes PulseBar (keeps your settings in %APPDATA%\PulseBar unless you pass -Settings).
param([switch]$Settings)
Get-Process PulseBar -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name PulseBar -ErrorAction SilentlyContinue
Remove-Item (Join-Path $env:LOCALAPPDATA 'Programs\PulseBar') -Recurse -Force -ErrorAction SilentlyContinue
if ($Settings) { Remove-Item (Join-Path $env:APPDATA 'PulseBar') -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host "PulseBar removed."
