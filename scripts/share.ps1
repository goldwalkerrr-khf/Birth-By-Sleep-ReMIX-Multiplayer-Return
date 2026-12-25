# Makes a ZIP of this MirageNet for another PC or another player: everyone needs exactly the same build to play together.
#   share.cmd                    build from the sources, then write dist\MirageNet-v<version>-<build id>.zip
#   share.cmd -OutDir <folder>   write the ZIP there instead
# There: extract the ZIP, double-click install.cmd and press Enter twice. Nothing has to be built and no other program is
# needed. The ZIP is made by tools\release\make-package.ps1, the same script that makes the release ZIPs, so it holds
# MirageNet's own files and the encryption library only: no game file, no settings, no logs.
param([string]$OutDir, [switch]$SkipBuild)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot   # the repository root (this script lives in scripts\)
. (Join-Path $PSScriptRoot 'common.ps1')
if (-not (Test-Path -LiteralPath (Join-Path $root 'src'))) { throw 'This is a MirageNet ZIP already: give the other player the ZIP you got.' }
if (-not $SkipBuild) { & (Join-Path $PSScriptRoot 'build.ps1') }

$m = Select-String -LiteralPath (Join-Path (Join-Path $root 'src') 'Mod.cs') -Pattern 'const string Version = "([^"]+)"'
$dll = Join-Path (Join-Path $root 'bin') 'MirageNet.dll'
$buildId = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($dll).ProductVersion
$tag = 'v' + $m.Matches[0].Groups[1].Value + '-' + $buildId
if (-not $OutDir) { $OutDir = Join-Path $root 'dist' }
$zip = Join-Path $OutDir "MirageNet-$tag.zip"
if (Test-Path -LiteralPath $zip) { Write-Host 'The ZIP of this build is there already.' }
else {
    & (Join-Path (Join-Path (Join-Path $root 'tools') 'release') 'make-package.ps1') -Tag $tag -OutDir $OutDir
    $notes = Join-Path $OutDir 'release-notes.md'   # for GitHub releases only
    if (Test-Path -LiteralPath $notes) { Remove-Item -LiteralPath $notes }
}
$zip = (Resolve-Path -LiteralPath $zip).Path

Write-Host ''
Write-Host "Give this file to the other PC: $zip" -ForegroundColor Green
Write-Host 'There: extract it, close the game, double-click install.cmd and press Enter twice.'
Write-Host "Everyone needs this build ($buildId)."
$game = @(Get-GameDirCandidates -RepoRoot $root) | Select-Object -First 1
if ($game) {
    $own = Join-Path $game 'MirageNet.dll'
    $ownId = $null
    if (Test-Path -LiteralPath $own) { $ownId = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($own).ProductVersion }
    if ($ownId -ne $buildId) { Write-Host 'Your own game has another build: run install.cmd here too, or the two can not connect.' -ForegroundColor Yellow }
}
if (Test-InteractiveConsole) { Start-Process explorer.exe ('/select,"' + $zip + '"') }
