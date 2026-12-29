# Installs Usage Monitor for the current user.
# Builds it from source with the C# compiler that ships with Windows (no downloads needed),
# copies it to %LOCALAPPDATA%\Programs\UsageMonitor, starts it now and every time you sign in.
$ErrorActionPreference = 'Stop'
$src  = Split-Path -Parent $MyInvocation.MyCommand.Path
$dest = Join-Path $env:LOCALAPPDATA 'Programs\UsageMonitor'

New-Item -ItemType Directory -Force $dest | Out-Null
Get-Process UsageMonitor, AIBatteryUsageMonitor, PulseBar -ErrorAction SilentlyContinue | Stop-Process -Force
Copy-Item (Join-Path $src 'UsageMonitor.cs'), (Join-Path $src 'build.ps1'), (Join-Path $src 'UsageMonitor.ico') $dest -Force
& (Join-Path $dest 'build.ps1')

$exe = Join-Path $dest 'UsageMonitor.exe'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
New-ItemProperty -Path $run -Name UsageMonitor -Value "`"$exe`"" -PropertyType String -Force | Out-Null
foreach ($old in 'AIBatteryUsageMonitor', 'PulseBar') { Remove-ItemProperty -Path $run -Name $old -ErrorAction SilentlyContinue }

# shortcuts on the desktop and in the Start menu (where you can right-click > Pin to taskbar)
$sh = New-Object -ComObject WScript.Shell
foreach ($folder in 'Desktop', 'Programs') {
  $sc = $sh.CreateShortcut((Join-Path ([Environment]::GetFolderPath($folder)) 'Usage Monitor.lnk'))
  $sc.TargetPath = $exe; $sc.WorkingDirectory = $dest
  $sc.IconLocation = "$exe,0"; $sc.Description = 'Usage Monitor: AI limits, battery power and system load on the taskbar'; $sc.Save()
}

# start through Explorer so it isn't tied to this terminal
Start-Process explorer.exe $exe
Write-Host "Usage Monitor is installed in $dest and will start when you sign in."
