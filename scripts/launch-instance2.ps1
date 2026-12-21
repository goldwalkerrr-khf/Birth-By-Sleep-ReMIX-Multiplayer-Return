# Starts a second, sandboxed copy of Birth by Sleep on this PC for two-player testing.
#   - Its saves/settings live in <game>\MirageNet\instance2\Documents (seeded once from your real save).
#     Your real save folder is never read for writing; if the redirect fails, the copy closes itself.
#   - Its log is <game>\MirageNet\logs\MirageNet.instance2.log; its Mirage Link window toggles with Ctrl+F11.
#   - Steam features are off in the copy (both copies share your Steam account); connect the two over LAN:
#     host in one copy ("Host on LAN"), then in the other use Direct IP 127.0.0.1:47821.
param([int]$Instance = 2, [string]$GameDir)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot   # the repository root (this script lives in scripts\)
. (Join-Path $PSScriptRoot 'common.ps1')
$GameDir = Find-GameDir -Explicit $GameDir -RepoRoot $root
$exe = Join-Path $GameDir $script:GameExeName
if (-not (Test-Path -LiteralPath (Join-Path $GameDir 'MirageNet.dll'))) { throw 'MirageNet is not installed; run install.cmd first.' }
if ($Instance -lt 2 -or $Instance -gt 6) { throw 'Instance must be 2..6' }

$env:SteamAppId = '2552430'
$env:SteamGameId = '2552430'
$env:MIRAGENET_INSTANCE = "$Instance"
$p = Start-Process -FilePath $exe -WorkingDirectory $GameDir -PassThru
Write-Host "Started test instance $Instance (process $($p.Id)). Mirage Link: Ctrl+F11. Saves: $GameDir\MirageNet\instance$Instance\Documents"
