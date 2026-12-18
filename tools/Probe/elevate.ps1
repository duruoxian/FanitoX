# Runs run-probe.bat elevated. The UAC prompt is for the user to accept.
# Use -PrepareOnly to only generate the batch file (lets you try it without elevation first).
param(
  [string]$DotNetRoot = $env:DOTNET_ROOT,
  [switch]$PrepareOnly
)
$bat = Join-Path $PSScriptRoot 'run-probe.bat'
$out = Join-Path $PSScriptRoot 'probe-out.txt'
$exe = Join-Path $PSScriptRoot 'bin\Release\net10.0\Probe.exe'
if (-not (Test-Path $exe)) { Write-Host "build the probe first: $exe missing"; exit 3 }
if (-not $DotNetRoot) { Write-Host 'pass -DotNetRoot <folder containing dotnet.exe>: the probe is a framework-dependent build'; exit 3 }

# cmd reads .bat files in the OEM code page, so non-ASCII paths are written in it (GBK on a zh-CN system).
# The runtime may be portable, so the app host needs DOTNET_ROOT to find it.
$lines = @(
  '@echo off',
  "set `"DOTNET_ROOT=$DotNetRoot`"",
  "set `"DOTNET_ROOT_X64=$DotNetRoot`"",
  "`"$exe`" > `"$out`" 2>&1",
  "echo exit=%ERRORLEVEL% >> `"$out`""
)
[System.Text.Encoding]::RegisterProvider([System.Text.CodePagesEncodingProvider]::Instance)
[System.IO.File]::WriteAllLines($bat, $lines, [System.Text.Encoding]::GetEncoding([System.Globalization.CultureInfo]::CurrentCulture.TextInfo.OEMCodePage))

if ($PrepareOnly) { Write-Host "wrote $bat"; exit 0 }

if (Test-Path $out) { Remove-Item $out -Force }
try {
  Start-Process -FilePath 'cmd.exe' -ArgumentList '/c', "`"$bat`"" -Verb RunAs -Wait -WindowStyle Hidden
  Write-Host "elevated run finished"
}
catch {
  Write-Host "elevation failed or was declined: $($_.Exception.Message)"
  exit 1
}
if (Test-Path $out) { Write-Host "output: $out" } else { Write-Host "no output file"; exit 2 }
