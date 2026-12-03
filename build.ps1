# Builds UsageMonitor.exe with the C# compiler that ships with Windows (.NET Framework 4.8; native on ARM64 and x64).
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = @(
  "$env:WINDIR\Microsoft.NET\FrameworkArm64\v4.0.30319\csc.exe",
  "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
  "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $csc) { throw "Couldn't find the .NET Framework 4 C# compiler." }
$fw = Split-Path $csc
Push-Location $here   # relative paths: the folder name may contain spaces
Get-Process UsageMonitor, AIBatteryUsageMonitor, PulseBar -ErrorAction SilentlyContinue | Stop-Process -Force
& $csc /nologo /codepage:65001 /target:winexe /platform:anycpu /optimize+ /out:"$here\UsageMonitor.exe" `
  /win32icon:UsageMonitor.ico /resource:UsageMonitor.ico,UsageMonitor.ico `
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
  /r:System.Management.dll /r:"$fw\System.Web.Extensions.dll" /r:"$fw\WPF\UIAutomationClient.dll" /r:"$fw\WPF\UIAutomationTypes.dll" /r:"$fw\WPF\WindowsBase.dll" `
  "$here\UsageMonitor.cs"
$code = $LASTEXITCODE; Pop-Location
if ($code -ne 0) { throw "Build failed" }
Write-Host "Built $here\UsageMonitor.exe"
