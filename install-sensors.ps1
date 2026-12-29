# Optional: CPU temperature and motherboard fan speeds. Run once from an administrator PowerShell.
# 1. installs the PawnIO kernel driver (its own setup window opens)
# 2. downloads LibreHardwareMonitorLib and its dependencies from nuget.org, checking each hash
# 3. builds a small helper into Program Files and runs it elevated at every sign-in
# Remove with uninstall-sensors.ps1.
#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression.FileSystem
$src  = Split-Path -Parent $MyInvocation.MyCommand.Path
$dest = Join-Path $env:ProgramFiles 'UsageMonitorSensor'
$task = 'UsageMonitorSensor'
if ($env:PROCESSOR_ARCHITECTURE -ne 'AMD64') { throw 'This installer supports x64 PCs only.' }

if (-not (Get-Service PawnIO -ErrorAction SilentlyContinue)) {
  Write-Host 'Installing the PawnIO driver...'
  winget install --id namazso.PawnIO --exact --version 2.2.0 --source winget --interactive
  if (-not (Get-Service PawnIO -ErrorAction SilentlyContinue)) { throw 'The PawnIO driver was not installed.' }
}

Stop-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue
Get-Process UsageMonitorSensor -ErrorAction SilentlyContinue | Stop-Process -Force
New-Item -ItemType Directory -Force $dest | Out-Null

# id, version, file inside the package, SHA-256 of the package
$packages = @(
  @('LibreHardwareMonitorLib', '0.9.6', 'runtimes/win-x64/lib/net472/LibreHardwareMonitorLib.dll', '60DB5E0D9135F4658B385CAE139D3B9EAEAC0A8E867D322D20B5DBE4C4039197'),
  @('BlackSharp.Core', '1.0.7', 'lib/net472/BlackSharp.Core.dll', '4F713FE18EE7C85A7C49F28309ADAA815714333326AA81FD4D4A81619ECAA0AB'),
  @('DiskInfoToolkit', '1.1.2', 'lib/net472/DiskInfoToolkit.dll', 'A997F0B3701E20B2AB9296E07EE4F74F877E75015277FB6BD314ADE1E2C4DB13'),
  @('HidSharp', '2.6.4', 'lib/net35/HidSharp.dll', 'CF55D4B4D7B42DC1D8496B7B592BA00D1ECD48A70BC07BD8DABD3E9976D108E7'),
  @('RAMSPDToolkit-NDD', '1.4.2', 'lib/net472/RAMSPDToolkit-NDD.dll', '57C893824A68C71538055F242586616D4205A671C300897C21B2A6F88270CE64'),
  @('System.Buffers', '4.6.1', 'lib/net462/System.Buffers.dll', 'B00451E91D016FBEC091AD1E361F3A7015E1D91D4047F7E48A74455B2A673D79'),
  @('System.CodeDom', '10.0.2', 'lib/net462/System.CodeDom.dll', '30028B346C7B99CCDC484EA7EDBDC7BD038B3C2F007E4E4CBFA3D45768651C2D'),
  @('System.Memory', '4.6.3', 'lib/net462/System.Memory.dll', '26078AEB758C9AE985E8BF851F973026061DA6A5EB4837204D0C2D2204C72955'),
  @('System.Numerics.Vectors', '4.6.1', 'lib/net462/System.Numerics.Vectors.dll', '2BC500A86DCB02F2032D6D877F9E2D6E9E4A79080E57239B4198679D4031F2C7'),
  @('System.Runtime.CompilerServices.Unsafe', '6.1.2', 'lib/net462/System.Runtime.CompilerServices.Unsafe.dll', '5F6A7F53AF3465F92BEB6DA873EBE0E496206C313313B98BADEE4355A6B25937'),
  @('System.Security.AccessControl', '6.0.0', 'runtimes/win/lib/net461/System.Security.AccessControl.dll', 'A8EC961016CDAF7123C92F9EB451BCFF331BB8F8C0F8EF9D8BBD7B24FF42C728'),
  @('System.Security.Principal.Windows', '5.0.0', 'runtimes/win/lib/net461/System.Security.Principal.Windows.dll', '081390C25F6F78592B28ADA853C24514488A221FE9F9A24EFAAF5373643FF3D6'),
  @('System.Threading.AccessControl', '10.0.3', 'lib/net462/System.Threading.AccessControl.dll', '9F4F28238E13C6CC47B789A4A1D5647997747594DFCFD45C1526F9B671CDE073')
)
foreach ($p in $packages) {
  $id, $ver, $entry, $hash = $p
  $l = $id.ToLower()
  # downloaded into the admin-only folder so nothing can swap it between the check and the use
  $pkg = Join-Path $dest "$l.nupkg"
  Write-Host "Downloading $id $ver..."
  Invoke-WebRequest -UseBasicParsing "https://api.nuget.org/v3-flatcontainer/$l/$ver/$l.$ver.nupkg" -OutFile $pkg
  if ((Get-FileHash $pkg -Algorithm SHA256).Hash -ne $hash) { Remove-Item $pkg; throw "$id $ver doesn't match its expected hash." }
  $zip = [IO.Compression.ZipFile]::OpenRead($pkg)
  try { [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry($entry), (Join-Path $dest (Split-Path $entry -Leaf)), $true) }
  finally { $zip.Dispose() }
  Remove-Item $pkg
}

Write-Host 'Building the sensor helper...'
Copy-Item (Join-Path $src 'SensorHelper.cs') $dest -Force
$exe = Join-Path $dest 'UsageMonitorSensor.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ `
  /out:"$exe" /r:"$dest\LibreHardwareMonitorLib.dll" (Join-Path $dest 'SensorHelper.cs')
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }

$user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
Register-ScheduledTask -TaskName $task -Force `
  -Action (New-ScheduledTaskAction -Execute $exe) `
  -Trigger (New-ScheduledTaskTrigger -AtLogOn -User $user) `
  -Principal (New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest) `
  -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero)) | Out-Null
Remove-Item (Join-Path $dest 'error.txt'), (Join-Path $dest 'found.txt') -ErrorAction SilentlyContinue
Start-ScheduledTask -TaskName $task

Start-Sleep -Seconds 10
if (Test-Path "$dest\error.txt") { Get-Content "$dest\error.txt"; throw 'The sensor helper failed to start.' }
Write-Host 'Sensors found:'
Get-Content "$dest\found.txt" -ErrorAction SilentlyContinue
Write-Host 'Current readings:'
Get-Content "$dest\sensors.txt"
