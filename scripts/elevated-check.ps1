# One UAC prompt for everything that needs administrator rights. Two modes:
#  - default: the sensor probe (LibreHardwareMonitor dump plus the HP BIOS mailbox, read-only), then the
#              installed app is started with its panel open.
#  - -FanTest: the HP fan write self-test (two moderate levels, read back, release), then the app.
# Run with PowerShell 7 (pwsh). The elevated step goes through a .bat because elevated
# powershell -File is unreliable on some machines, and cmd reads .bat files in the OEM code page.
param(
  [string]$DotNetRoot = $env:DOTNET_ROOT,
  [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Fanito'),
  [switch]$FanTest
)
$probeDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'tools\Probe'
$probe = Join-Path $probeDir 'bin\Release\net10.0\Probe.exe'
$out = Join-Path $probeDir $(if ($FanTest) { 'fan-test-out.txt' } else { 'probe-out.txt' })
$probeArgs = if ($FanTest) { ' --fan-test' } else { '' }
$app = Join-Path $InstallDir 'Fanito.exe'
if (-not $DotNetRoot) { throw 'pass -DotNetRoot <folder containing dotnet.exe> (the probe is a framework-dependent build)' }
if (-not (Test-Path $probe)) { throw "build the probe first: $probe missing" }
if (-not (Test-Path $app)) { throw "install the app first: $app missing" }

$bat = Join-Path $env:TEMP 'fanito-elevated-check.bat'
$lines = @(
  '@echo off',
  "set `"DOTNET_ROOT=$DotNetRoot`"",
  "set `"DOTNET_ROOT_X64=$DotNetRoot`"",
  "`"$probe`"$probeArgs > `"$out`" 2>&1",
  "start `"`" `"$app`" --panel"
)
[System.Text.Encoding]::RegisterProvider([System.Text.CodePagesEncodingProvider]::Instance)
[System.IO.File]::WriteAllLines($bat, $lines, [System.Text.Encoding]::GetEncoding([System.Globalization.CultureInfo]::CurrentCulture.TextInfo.OEMCodePage))

if (Test-Path $out) { Remove-Item $out -Force }
Start-Process -FilePath 'cmd.exe' -ArgumentList '/c', "`"$bat`"" -Verb RunAs -Wait -WindowStyle Hidden
Remove-Item $bat -Force -ErrorAction SilentlyContinue

Write-Host "`n===== probe summary ====="
if (Test-Path $out) {
  if ($FanTest) {
    Get-Content $out -Encoding UTF8
  }
  else {
    Get-Content $out -Encoding UTF8 | Where-Object { $_ -match 'admin=|HAWK|driver|Open |Close|HP BIOS|board |available=|system data|fan table|fan speeds|max fan|chassis|Temperature (CPU Package|Core Max)|\[Storage|\[Motherboard|CONTROL| Fan ' } | ForEach-Object { $_.Substring(0, [Math]::Min(170, $_.Length)) }
  }
  Write-Host "full output: $out"
}
else { Write-Host 'no probe output was produced' }
