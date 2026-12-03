# Installs AI & Battery Usage Monitor for the current user.
# Builds it from source with the C# compiler that ships with Windows (no downloads needed),
# copies it to %LOCALAPPDATA%\Programs\AIBatteryUsageMonitor, starts it now and every time you sign in.
$ErrorActionPreference = 'Stop'
$src  = Split-Path -Parent $MyInvocation.MyCommand.Path
$dest = Join-Path $env:LOCALAPPDATA 'Programs\AIBatteryUsageMonitor'

New-Item -ItemType Directory -Force $dest | Out-Null
Get-Process AIBatteryUsageMonitor, PulseBar -ErrorAction SilentlyContinue | Stop-Process -Force
Copy-Item (Join-Path $src 'AIBatteryUsageMonitor.cs'), (Join-Path $src 'build.ps1') $dest -Force
& (Join-Path $dest 'build.ps1')

$exe = Join-Path $dest 'AIBatteryUsageMonitor.exe'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
New-ItemProperty -Path $run -Name AIBatteryUsageMonitor -Value "`"$exe`"" -PropertyType String -Force | Out-Null
Remove-ItemProperty -Path $run -Name PulseBar -ErrorAction SilentlyContinue

# start through Explorer so it isn't tied to this terminal
Start-Process explorer.exe $exe
Write-Host "AI & Battery Usage Monitor is installed in $dest and will start when you sign in."
