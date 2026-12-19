# Builds the self-contained app and installs it for the current user. Needs no administrator rights.
# Run with PowerShell 7 (pwsh): the script contains Chinese text.
param(
  [string]$DotNet = '',
  [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Fanito'),
  [string]$Desktop = [Environment]::GetFolderPath('Desktop'),
  [switch]$SkipBuild
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $root 'artifacts\publish'

# $DotNet is the dotnet.exe to build with: PATH, or $DOTNET_ROOT for a portable SDK.
if (-not $DotNet) {
  $DotNet = if ($env:DOTNET_ROOT -and (Test-Path (Join-Path $env:DOTNET_ROOT 'dotnet.exe'))) { Join-Path $env:DOTNET_ROOT 'dotnet.exe' } else { 'dotnet' }
}

if (-not $SkipBuild) {
  # MSBuild skips a copy when the source file's timestamp is older than the copy already on disk, which
  # happens when a newer package version ships files with older dates. Clear every previous output first.
  foreach ($stale in @((Join-Path $root 'src\Fanito\bin\Release\net10.0-windows\win-x64'), (Join-Path $root 'src\Fanito\obj\Release\net10.0-windows\win-x64'), $stage)) {
    if (Test-Path $stale) { Remove-Item $stale -Recurse -Force }
  }
  & $DotNet publish (Join-Path $root 'src\Fanito\Fanito.csproj') -c Release -r win-x64 --self-contained true -o $stage --nologo -v q
  if ($LASTEXITCODE -ne 0) { throw "publish failed with exit code $LASTEXITCODE" }
}

$running = Get-Process Fanito -ErrorAction SilentlyContinue
if ($running) { throw "Fanito is running (pid $($running.Id -join ', ')). Exit it from the tray first." }

New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
robocopy $stage $InstallDir /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy failed with exit code $LASTEXITCODE" }

$exe = Join-Path $InstallDir 'Fanito.exe'
$shell = New-Object -ComObject WScript.Shell
$links = @((Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Fanito.lnk'))
if ($Desktop -and (Test-Path $Desktop)) { $links += (Join-Path $Desktop 'Fanito.lnk') }
foreach ($link in $links) {
  $shortcut = $shell.CreateShortcut($link)
  $shortcut.TargetPath = $exe
  $shortcut.WorkingDirectory = $InstallDir
  $shortcut.IconLocation = "$exe,0"
  $shortcut.Description = 'Fanito - 风扇与温度监控'
  $shortcut.Save()
}

$size = (Get-ChildItem $InstallDir -Recurse -File | Measure-Object Length -Sum).Sum
'installed to {0} ({1:N0} MB)' -f $InstallDir, ($size / 1MB)
$links | ForEach-Object { "shortcut: $_" }
