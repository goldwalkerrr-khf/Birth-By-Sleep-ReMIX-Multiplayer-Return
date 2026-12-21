# Shared helpers for MirageNet's PowerShell scripts (dot-source this file).

$script:GameExeName = 'KINGDOM HEARTS Birth by Sleep FINAL MIX.exe'
$script:GameFolderName = 'KINGDOM HEARTS -HD 1.5+2.5 ReMIX-'
$script:GameProcessName = 'KINGDOM HEARTS Birth by Sleep FINAL MIX'

# The supported game build: the Steam exe of July 2024 (Steam buildid 15194255). These two values must equal
# Addresses.PeTimeDateStamp and Addresses.PeSizeOfImage in src/Game/Addresses.cs; tools/test-install.ps1 checks that.
$script:SupportedTimeDateStamp = 0x669E3897
$script:SupportedSizeOfImage = 0x111BC000
$script:SupportedBuildText = 'the Steam release of July 2024 (Steam buildid 15194255)'

# Finds the KINGDOM HEARTS HD 1.5+2.5 ReMIX install folder (the one containing the Birth by Sleep exe).
# An explicit -GameDir must contain the exe. Otherwise: the MIRAGENET_GAME_DIR environment variable, the folder two
# levels above this repository (when it is kept inside the game's STEAM folder), then every Steam library listed in
# libraryfolders.vdf (skipped where there is no Steam registry key).
function Find-GameDir {
    param([string]$Explicit, [string]$RepoRoot)

    if ($Explicit) {
        if (-not (Test-Path -LiteralPath (Join-Path $Explicit $script:GameExeName))) {
            throw ("'" + $Explicit + "' does not contain '" + $script:GameExeName + "'. Pass the folder that holds the game exe.")
        }
        return (Resolve-Path -LiteralPath $Explicit).Path
    }

    $candidates = New-Object System.Collections.Generic.List[string]
    if ($env:MIRAGENET_GAME_DIR) { $candidates.Add($env:MIRAGENET_GAME_DIR) }
    if ($RepoRoot) { $candidates.Add((Join-Path (Join-Path $RepoRoot '..') '..')) }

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

function Assert-GameNotRunning {
    param([string]$Action)
    if (Get-Process -Name $script:GameProcessName -ErrorAction SilentlyContinue) {
        throw ("Birth by Sleep is running. Close the game before " + $Action + ".")
    }
}

# Reads the build fingerprint from an exe's PE header: TimeDateStamp (PE header + 8) and SizeOfImage (optional
# header + 56, the optional header starting at PE header + 24). Returns $null if the file isn't a PE image.
function Get-ExeBuild {
    param([string]$Path)
    $fs = [System.IO.File]::OpenRead($Path)
    try {
        $r = New-Object System.IO.BinaryReader($fs)
        if ($fs.Length -lt 0x40 -or $r.ReadUInt16() -ne 0x5A4D) { return $null }    # 'MZ'
        $fs.Position = 0x3C
        $pe = $r.ReadInt32()                                                        # e_lfanew
        if ($pe -lt 0x40 -or $pe + 24 + 60 -gt $fs.Length) { return $null }
        $fs.Position = $pe
        if ($r.ReadUInt32() -ne 0x00004550) { return $null }                       # 'PE\0\0'
        $fs.Position = $pe + 8
        $stamp = $r.ReadUInt32()
        $fs.Position = $pe + 24 + 56
        $size = $r.ReadUInt32()
        return New-Object PSObject -Property @{
            TimeDateStamp = $stamp
            SizeOfImage = $size
            Supported = ($stamp -eq $script:SupportedTimeDateStamp -and $size -eq $script:SupportedSizeOfImage)
            Text = ('timestamp 0x{0:X8}, image size 0x{1:X8}' -f $stamp, $size)
        }
    }
    finally { $fs.Dispose() }
}

function Get-Sha256 {
    param([string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

# Copies a file into place without leaving a half-written file behind: first to a temporary name in the target
# folder, checked against the source, then renamed over the target in one step.
function Copy-FileSafely {
    param([string]$Source, [string]$Destination)
    $tmp = $Destination + '.miragenet-tmp'
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force }
    Copy-Item -LiteralPath $Source -Destination $tmp
    try {
        if ((Get-Sha256 $tmp) -ne (Get-Sha256 $Source)) {
            throw ("Copying to " + $Destination + " failed (the copy differs from the original). Nothing was replaced.")
        }
        Move-FileIntoPlace $tmp $Destination
    }
    finally { if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force } }
}

# Renames a finished temporary file over its target (or to it, if there is none yet) in one step.
function Move-FileIntoPlace {
    param([string]$Temp, [string]$Destination)
    # [NullString]::Value: a plain $null would reach .NET as an empty string (an invalid backup path).
    if (Test-Path -LiteralPath $Destination) { [System.IO.File]::Replace($Temp, $Destination, [NullString]::Value) }
    else { [System.IO.File]::Move($Temp, $Destination) }
}

# True for a config backup name the installer makes ("<exe>.config.bak-yyyyMMdd-HHmmss"), a plain name in the game
# folder. Anything else read from an install record (a path, "..") is refused, so a damaged or edited record can't make
# the uninstaller move a file from elsewhere.
function Test-BackupName {
    param([string]$Name)
    if (-not $Name) { return $false }
    return $Name -match ('^' + [regex]::Escape($script:GameExeName + '.config') + '\.bak-\d{8}-\d{6}$')
}

function Read-InstallManifest {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    try { return (Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json) }
    catch { Write-Warning ("Ignoring an unreadable install record: " + $Path); return $null }
}
