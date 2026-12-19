# Publishes the self-contained build and zips it for a GitHub Release.
# Output: artifacts\Fanito-<version>-win-x64.zip (the exe sits at the archive root).
param(
  [string]$DotNet = '',
  [string]$Version = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $root 'artifacts\publish'

# $DotNet is the dotnet.exe to build with: PATH, or $DOTNET_ROOT for a portable SDK.
if (-not $DotNet) {
  $DotNet = if ($env:DOTNET_ROOT -and (Test-Path (Join-Path $env:DOTNET_ROOT 'dotnet.exe'))) { Join-Path $env:DOTNET_ROOT 'dotnet.exe' } else { 'dotnet' }
}
if (-not $Version) {
  $project = [xml](Get-Content (Join-Path $root 'src\Fanito\Fanito.csproj') -Raw)
  $Version = @($project.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1)[0].Version
}

# MSBuild skips a copy when the source file's timestamp is older than the copy already on disk, which
# happens when a newer package version ships files with older dates. Clear every previous output first.
foreach ($stale in @((Join-Path $root 'src\Fanito\bin\Release\net10.0-windows\win-x64'), (Join-Path $root 'src\Fanito\obj\Release\net10.0-windows\win-x64'), $stage)) {
  if (Test-Path $stale) { Remove-Item $stale -Recurse -Force }
}

& $DotNet publish (Join-Path $root 'src\Fanito\Fanito.csproj') -c Release -r win-x64 --self-contained true -o $stage --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "publish failed with exit code $LASTEXITCODE" }

$zip = Join-Path $root "artifacts\Fanito-$Version-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
'{0} ({1:N1} MB)' -f $zip, ((Get-Item $zip).Length / 1MB)
