# Installs PulseBar for the current user.
# Builds it from source with the C# compiler that ships with Windows (no downloads needed),
# copies it to %LOCALAPPDATA%\Programs\PulseBar, starts it now and every time you sign in.
$ErrorActionPreference = 'Stop'
$src  = Split-Path -Parent $MyInvocation.MyCommand.Path
$dest = Join-Path $env:LOCALAPPDATA 'Programs\PulseBar'

New-Item -ItemType Directory -Force $dest | Out-Null
Get-Process PulseBar -ErrorAction SilentlyContinue | Stop-Process -Force
Copy-Item (Join-Path $src 'PulseBar.cs'), (Join-Path $src 'build.ps1') $dest -Force
& (Join-Path $dest 'build.ps1')

$exe = Join-Path $dest 'PulseBar.exe'
New-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name PulseBar `
  -Value "`"$exe`"" -PropertyType String -Force | Out-Null

# start through Explorer so it isn't tied to this terminal
Start-Process explorer.exe $exe
Write-Host "PulseBar is installed in $dest and will start when you sign in."
