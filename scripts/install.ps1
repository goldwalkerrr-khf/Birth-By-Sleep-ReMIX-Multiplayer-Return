# Installs MirageNet into the KINGDOM HEARTS HD 1.5+2.5 ReMIX folder (Birth by Sleep only).
# Adds two files next to the game executables and changes nothing else:
#   MirageNet.dll
#   KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config
# Run uninstall.cmd to remove them again.
param([string]$GameDir)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot   # the repository root (this script lives in scripts\)
. (Join-Path $PSScriptRoot 'common.ps1')
$GameDir = Find-GameDir -Explicit $GameDir -RepoRoot $root
$exeName = $script:GameExeName

# Always build: an existing DLL may be from before the last update of this folder.
$dll = Join-Path $root 'bin\MirageNet.dll'
& (Join-Path $PSScriptRoot 'build.ps1')

if (Get-Process -Name 'KINGDOM HEARTS Birth by Sleep FINAL MIX' -ErrorAction SilentlyContinue) {
    throw 'Close Birth by Sleep before installing.'
}

$config = Join-Path $GameDir "$exeName.config"
if ((Test-Path -LiteralPath $config) -and -not (Select-String -LiteralPath $config -SimpleMatch 'MirageNet.Loader' -Quiet)) {
    $backup = "$config.bak-" + (Get-Date -Format 'yyyyMMdd-HHmmss')
    Copy-Item -LiteralPath $config $backup
    Write-Warning "An existing (non-MirageNet) config was backed up to $backup. If another mod needs it, its settings must be merged by hand."
}

Copy-Item -LiteralPath $dll (Join-Path $GameDir 'MirageNet.dll') -Force
Copy-Item -LiteralPath (Join-Path $root "loader\$exeName.config") $config -Force
New-Item -ItemType Directory -Force (Join-Path $GameDir 'MirageNet') | Out-Null

Write-Host ''
Write-Host "MirageNet installed into $GameDir" -ForegroundColor Green
Write-Host 'Start Birth by Sleep from Steam as usual. The Mirage Link window opens (Ctrl+F12 toggles it).'
Write-Host "Logs:     $GameDir\MirageNet\logs\MirageNet.log"
Write-Host "Settings: $GameDir\MirageNet\MirageNet.ini (created on first start)"
Write-Host 'If Windows Firewall asks about KINGDOM HEARTS when you host on LAN, allow it on private networks.'
