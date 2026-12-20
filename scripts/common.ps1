# Shared helpers for MirageNet's PowerShell scripts (dot-source this file).

$script:GameExeName = 'KINGDOM HEARTS Birth by Sleep FINAL MIX.exe'
$script:GameFolderName = 'KINGDOM HEARTS -HD 1.5+2.5 ReMIX-'

# Finds the KINGDOM HEARTS HD 1.5+2.5 ReMIX install folder (the one containing the Birth by Sleep exe).
# Order: -GameDir argument, MIRAGENET_GAME_DIR environment variable, the folder two levels above this repository
# (when it is kept inside the game's STEAM folder), then every Steam library listed in libraryfolders.vdf.
function Find-GameDir {
    param([string]$Explicit, [string]$RepoRoot)

    $candidates = New-Object System.Collections.Generic.List[string]
    if ($Explicit) { $candidates.Add($Explicit) }
    if ($env:MIRAGENET_GAME_DIR) { $candidates.Add($env:MIRAGENET_GAME_DIR) }
    if ($RepoRoot) { $candidates.Add((Join-Path $RepoRoot '..\..')) }

    $steam = $null
    try { $steam = (Get-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -ErrorAction Stop).SteamPath } catch { }
    if ($steam) {
        $libraries = New-Object System.Collections.Generic.List[string]
        $libraries.Add($steam)
        $vdf = Join-Path $steam 'steamapps\libraryfolders.vdf'
        if (Test-Path -LiteralPath $vdf) {
            foreach ($m in (Select-String -LiteralPath $vdf -Pattern '"path"\s+"([^"]+)"' -AllMatches).Matches) {
                $libraries.Add(($m.Groups[1].Value -replace '\\\\', '\'))
            }
        }
        foreach ($lib in $libraries) { $candidates.Add((Join-Path $lib ("steamapps\common\" + $script:GameFolderName))) }
    }

    foreach ($c in $candidates) {
        if ($c -and (Test-Path -LiteralPath (Join-Path $c $script:GameExeName))) {
            return (Resolve-Path -LiteralPath $c).Path
        }
    }
    throw ("Could not find '" + $script:GameExeName + "'. Pass -GameDir <game folder> or set MIRAGENET_GAME_DIR.")
}
