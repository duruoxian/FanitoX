# Removes Fanito: scheduled task, shortcuts, program folder and (unless -KeepData) settings and history.
# The scheduled task step needs administrator rights; everything else is per-user.
param(
  [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Fanito'),
  [string]$Desktop = [Environment]::GetFolderPath('Desktop'),
  [switch]$KeepData
)
$ErrorActionPreference = 'Continue'
Get-Process Fanito -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500
schtasks.exe /Delete /TN Fanito /F 2>$null | Out-Null
"scheduled task removed: $($LASTEXITCODE -eq 0)"
$links = @((Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Fanito.lnk'))
if ($Desktop) { $links += (Join-Path $Desktop 'Fanito.lnk') }
foreach ($link in $links) {
  if (Test-Path $link) { Remove-Item $link -Force; "removed shortcut: $link" }
}
if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force; "removed: $InstallDir" }
$dataDir = Join-Path $env:LOCALAPPDATA 'Fanito'
if (-not $KeepData -and (Test-Path $dataDir)) {
  Remove-Item $dataDir -Recurse -Force
  "removed settings and history: $dataDir"
}
