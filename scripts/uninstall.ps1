# Removes MirageNet from the game folder. Keeps MirageNet\ (settings, logs, research dumps) unless -Purge is given.
param([string]$GameDir, [switch]$Purge)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot   # the repository root (this script lives in scripts\)
. (Join-Path $PSScriptRoot 'common.ps1')
$GameDir = Find-GameDir -Explicit $GameDir -RepoRoot $root
$exeName = $script:GameExeName

if (Get-Process -Name 'KINGDOM HEARTS Birth by Sleep FINAL MIX' -ErrorAction SilentlyContinue) {
    throw 'Close Birth by Sleep before uninstalling.'
}

$config = Join-Path $GameDir "$exeName.config"
if ((Test-Path -LiteralPath $config) -and (Select-String -LiteralPath $config -SimpleMatch 'MirageNet.Loader' -Quiet)) {
    Remove-Item -LiteralPath $config
    Write-Host "Removed $config"
}
$dll = Join-Path $GameDir 'MirageNet.dll'
if (Test-Path -LiteralPath $dll) { Remove-Item -LiteralPath $dll; Write-Host "Removed $dll" }

if ($Purge) {
    $data = Join-Path $GameDir 'MirageNet'
    if (Test-Path -LiteralPath $data) { Remove-Item -LiteralPath $data -Recurse; Write-Host "Removed $data" }
}
Write-Host 'MirageNet uninstalled. The game is back to its original state.' -ForegroundColor Green
