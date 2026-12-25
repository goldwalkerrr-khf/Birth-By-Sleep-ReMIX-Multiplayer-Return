# Shared helpers for MirageNet's PowerShell scripts (dot-source this file).

$script:GameExeName = 'KINGDOM HEARTS Birth by Sleep FINAL MIX.exe'
$script:GameFolderName = 'KINGDOM HEARTS -HD 1.5+2.5 ReMIX-'
$script:GameProcessName = 'KINGDOM HEARTS Birth by Sleep FINAL MIX'

# The supported game build: the Steam exe of July 2024 (Steam buildid 15194255). These two values must equal
# Addresses.PeTimeDateStamp and Addresses.PeSizeOfImage in src/Game/Addresses.cs; tools/test-install.ps1 checks that.
$script:SupportedTimeDateStamp = 0x669E3897
$script:SupportedSizeOfImage = 0x111BC000
$script:SupportedBuildText = 'the Steam release of July 2024 (Steam buildid 15194255)'

# The one third-party file next to MirageNet.dll: BouncyCastle.Cryptography (MIT), pinned by SHA-256. This must equal
# Dependencies.BouncyCastleDllSha256 in src/Core/Dependencies.cs; tools/test-install.ps1 checks that.
$script:BouncyCastleFile = 'BouncyCastle.Cryptography.dll'
$script:BouncyCastleSha256 = '4f96977e9c67334742c683410b3a361258219f0d3084a5e0bc10fba96cf23a0d'
# Every BouncyCastle DLL a MirageNet release has shipped (the current pin included; add a pin here when it changes, and
# keep the old ones). A file with one of these hashes next to MirageNet.dll is MirageNet's own, even without a record.
# Same list as BOUNCYCASTLE_PUBLISHED_SHA256 in common.sh; tools/test-install.ps1 checks that.
$script:BouncyCastlePublishedSha256 = @(
    '4f96977e9c67334742c683410b3a361258219f0d3084a5e0bc10fba96cf23a0d'
)

# Finds the KINGDOM HEARTS HD 1.5+2.5 ReMIX install folder (the one containing the Birth by Sleep exe).
# An explicit -GameDir must contain the exe. Otherwise the first of Get-GameDirCandidates: the MIRAGENET_GAME_DIR
# environment variable, the folder two levels above this repository (when it is kept inside the game's STEAM folder),
# then every Steam library listed in libraryfolders.vdf (skipped where Steam isn't installed).
function Find-GameDir {
    param([string]$Explicit, [string]$RepoRoot)

    if ($Explicit) {
        if (-not (Test-Path -LiteralPath (Join-Path $Explicit $script:GameExeName))) {
            throw ("'" + $Explicit + "' does not contain '" + $script:GameExeName + "'. Pass the folder that holds the game exe.")
        }
        return (Resolve-Path -LiteralPath $Explicit).Path
    }
    $candidates = @(Get-GameDirCandidates -RepoRoot $RepoRoot)
    if ($candidates.Count -gt 0) { return $candidates[0] }
    throw ("Could not find '" + $script:GameExeName + "'. Pass -GameDir <game folder> or set MIRAGENET_GAME_DIR.")
}

# Every game folder found, in this order and each once: MIRAGENET_GAME_DIR, the folder two levels above $RepoRoot,
# then the Steam libraries (Get-SteamRoot, Get-GameCandidates).
function Get-GameDirCandidates {
    param([string]$RepoRoot)
    $found = New-Object System.Collections.Generic.List[string]
    $seen = @{}
    if ($env:MIRAGENET_GAME_DIR) { Add-GameCandidate $found $seen $env:MIRAGENET_GAME_DIR }
    if ($RepoRoot) { Add-GameCandidate $found $seen ([System.IO.Path]::Combine($RepoRoot, '..', '..')) }
    foreach ($c in @(Get-GameCandidates -SteamRoot (Get-SteamRoot))) { Add-GameCandidate $found $seen $c }
    return $found.ToArray()
}

# The Steam folder: MIRAGENET_STEAM_ROOT if set (the tests use a fake one), else Steam's registry entry; $null if
# there is neither.
function Get-SteamRoot {
    if ($env:MIRAGENET_STEAM_ROOT) { return $env:MIRAGENET_STEAM_ROOT }
    try { return (Get-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -ErrorAction Stop).SteamPath } catch { return $null }
}

# The game folders in the Steam root's own library and in every library its steamapps\libraryfolders.vdf lists, in
# that order and each once. Only folders that hold the game exe count. Reads files only; no registry.
function Get-GameCandidates {
    param([string]$SteamRoot)
    $found = New-Object System.Collections.Generic.List[string]
    if (-not $SteamRoot -or -not (Test-Path -LiteralPath $SteamRoot -PathType Container)) { return @() }
    $libraries = New-Object System.Collections.Generic.List[string]
    $libraries.Add($SteamRoot)
    $vdf = [System.IO.Path]::Combine($SteamRoot, 'steamapps', 'libraryfolders.vdf')
    if (Test-Path -LiteralPath $vdf -PathType Leaf) {
        try { foreach ($p in @(Get-SteamLibraryPaths ([System.IO.File]::ReadAllText($vdf)))) { $libraries.Add($p) } }
        catch { Write-Warning ("Could not read " + $vdf + ": " + $_.Exception.Message) }
    }
    $seen = @{}
    foreach ($lib in $libraries) {
        # Path.Combine, not Join-Path: Join-Path fails on a drive that isn't there (an unplugged library disk).
        try { Add-GameCandidate $found $seen ([System.IO.Path]::Combine($lib, 'steamapps', 'common', $script:GameFolderName)) } catch { }
    }
    return $found.ToArray()
}

# Adds $Dir to $List if it holds the game exe and isn't there yet (compared as full paths, ignoring case).
function Add-GameCandidate {
    param($List, [hashtable]$Seen, [string]$Dir)
    if (-not $Dir) { return }
    if (-not (Test-Path -LiteralPath ([System.IO.Path]::Combine($Dir, $script:GameExeName)))) { return }
    $full = (Resolve-Path -LiteralPath $Dir).Path
    $key = [System.IO.Path]::GetFullPath($full).TrimEnd('\', '/')
    if ($Seen.ContainsKey($key)) { return }
    $Seen[$key] = $true
    $List.Add($full)
}

# The library folders listed in the text of a Steam libraryfolders.vdf, in file order. Steam writes each library as
# "path" "<folder>" inside a numbered block, with backslashes and quotes escaped by a backslash; older versions wrote
# "<number>" "<folder>" at the top level instead. Pure: reads nothing but the text given.
function Get-SteamLibraryPaths {
    param([string]$VdfText)
    $paths = New-Object System.Collections.Generic.List[string]
    if (-not $VdfText) { return @() }
    $depth = 0
    $key = $null
    foreach ($t in [regex]::Matches($VdfText, '"((?:[^"\\]|\\.)*)"|[{}]')) {
        if ($t.Value -eq '{') { $depth++; $key = $null; continue }
        if ($t.Value -eq '}') { $depth--; $key = $null; continue }
        $s = [regex]::Replace($t.Groups[1].Value, '\\(.)', '$1')
        if ($null -eq $key) { $key = $s; continue }
        if ($key -eq 'path' -or ($depth -eq 1 -and $key -match '^\d+$')) { $paths.Add($s) }
        $key = $null
    }
    return $paths.ToArray()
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

# True for a config backup name the installer makes ("<exe>.config.bak-yyyyMMdd-HHmmss", with "-2", "-3"... when
# that name is taken), a plain name in the game folder. Anything else read from an install record (a path, "..") is
# refused, so a damaged or edited record can't make the uninstaller move a file from elsewhere.
function Test-BackupName {
    param([string]$Name)
    if (-not $Name) { return $false }
    return $Name -match ('^' + [regex]::Escape($script:GameExeName + '.config') + '\.bak-\d{8}-\d{6}(-\d+)?$')
}

function Read-InstallManifest {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    try { return (Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json) }
    catch { Write-Warning ("Ignoring an unreadable install record: " + $Path); return $null }
}

# True when a script should run the guided mode: started without any argument, in a console where someone can answer.
function Use-GuidedMode {
    param([int]$ArgCount)
    return ($ArgCount -eq 0 -and (Test-InteractiveConsole))
}

# False in CI, under -NonInteractive, when input or output is redirected, or outside a console window, so nothing there
# ever waits for an answer.
function Test-InteractiveConsole {
    if ($env:CI -or $env:GITHUB_ACTIONS -or $env:TF_BUILD) { return $false }
    if (-not [Environment]::UserInteractive) { return $false }
    if ($Host.Name -ne 'ConsoleHost') { return $false }
    foreach ($a in [Environment]::GetCommandLineArgs()) { if ($a -match '^[-/]noni') { return $false } }
    try { if ([Console]::IsInputRedirected -or [Console]::IsOutputRedirected) { return $false } } catch { return $false }
    return $true
}

# The guided mode (install.cmd or uninstall.cmd double-clicked): a menu, the game folder found through Steam (a choice
# if there are several, a typed folder if there are none), the plan (the -WhatIf output), then a yes/no question before
# anything changes. $Ask reads one answer (Read-Host); $null, meaning no more input, quits. Enter alone takes $Default
# in the menu (1 for install.cmd, 2 for uninstall.cmd) and means yes to installing, no to uninstalling: with the game
# in one place, double-clicking install.cmd and pressing Enter twice is the whole installation.
function Invoke-Guided {
    param([string]$ScriptsDir, [string]$RepoRoot, [string]$Default = '1', [scriptblock]$Ask = { param([string]$Prompt) Read-Host $Prompt })
    $install = Join-Path $ScriptsDir 'install.ps1'
    $uninstall = Join-Path $ScriptsDir 'uninstall.ps1'
    Write-Host 'MirageNet (Birth by Sleep multiplayer)'
    Write-Host ''
    Write-Host '  1  Install or update'
    Write-Host '  2  Uninstall'
    Write-Host '  3  Check only (changes nothing)'
    Write-Host '  Q  Quit'
    $choice = $null
    for ($try = 0; -not $choice; $try++) {
        if ($try -ge 5) { return }
        $a = & $Ask ('Press Enter for ' + $Default + ', or type 1, 2, 3 or Q')
        if ($null -eq $a) { return }
        $a = $a.Trim().ToUpperInvariant()
        if ($a -eq '') { $a = $Default }
        if ($a -eq 'Q') { return }
        if (@('1', '2', '3') -contains $a) { $choice = $a } else { Write-Host 'Please type 1, 2, 3 or Q.' }
    }

    $dir = Select-GameDir -RepoRoot $RepoRoot -Ask $Ask
    if (-not $dir) { Write-Host 'Nothing was changed.'; return }
    Write-Host ''

    if ($choice -eq '3') {
        Show-GameCheck $dir
        Write-Host ''
        Write-Host 'What installing would do:'
        try { & $install -GameDir $dir -WhatIf } catch { Write-Host $_.Exception.Message -ForegroundColor Yellow }
        return
    }
    $run = $install
    $question = 'Install now? Press Enter for yes, N for no [Y/n]'
    $yes = @('', 'Y', 'YES')
    if ($choice -eq '2') { $run = $uninstall; $question = 'Uninstall now? [y/N]'; $yes = @('Y', 'YES') }
    Write-Host 'The plan:'
    try { & $run -GameDir $dir -WhatIf }
    catch {
        Write-Host $_.Exception.Message -ForegroundColor Red
        Write-Host 'Nothing was changed.'
        return
    }
    Write-Host ''
    $a = & $Ask $question
    if ($null -eq $a -or $yes -notcontains $a.Trim().ToUpperInvariant()) { Write-Host 'Nothing was changed.'; return }
    Write-Host ''
    try { & $run -GameDir $dir } catch { Write-Host $_.Exception.Message -ForegroundColor Red }
}

# The game folder for the guided mode: the one found, a choice among several, or one typed in. $null to quit.
function Select-GameDir {
    param([string]$RepoRoot, [scriptblock]$Ask)
    $c = @(Get-GameDirCandidates -RepoRoot $RepoRoot)
    if ($c.Count -eq 1) {
        Write-Host ('Game folder: ' + $c[0])
        return $c[0]
    }
    if ($c.Count -gt 1) {
        Write-Host 'The game is in more than one place:'
        for ($i = 0; $i -lt $c.Count; $i++) { Write-Host ('  {0}  {1}' -f ($i + 1), $c[$i]) }
        for ($try = 0; $try -lt 5; $try++) {
            $a = & $Ask ('Which one? (1-' + $c.Count + ', or Enter to quit)')
            if ($null -eq $a -or $a.Trim() -eq '' -or $a.Trim() -eq 'q') { return $null }
            $n = 0
            if ([int]::TryParse($a.Trim(), [ref]$n) -and $n -ge 1 -and $n -le $c.Count) { return $c[$n - 1] }
            Write-Host ('Please type a number from 1 to ' + $c.Count + '.')
        }
        return $null
    }
    Write-Host 'The game was not found in your Steam libraries.'
    Write-Host 'In Steam: right-click the game > Manage > Browse local files shows its folder.'
    for ($try = 0; $try -lt 5; $try++) {
        $a = & $Ask ('Paste the game folder (the one holding ' + $script:GameExeName + '), or press Enter to quit')
        if ($null -eq $a) { return $null }
        $a = $a.Trim().Trim('"').Trim()
        if (-not $a) { return $null }
        $ok = $false
        try { $ok = Test-Path -LiteralPath ([System.IO.Path]::Combine($a, $script:GameExeName)) -PathType Leaf } catch { }
        if ($ok) { return (Resolve-Path -LiteralPath $a).Path }
        Write-Host ('That folder does not hold ' + $script:GameExeName + '.')
    }
    return $null
}

# "Check only": the exe build and whether MirageNet is installed.
function Show-GameCheck {
    param([string]$Dir)
    $b = Get-ExeBuild (Join-Path $Dir $script:GameExeName)
    if ($b -and $b.Supported) { Write-Host ('Game exe: the supported build (' + $b.Text + ').') }
    elseif ($b) { Write-Host ('Game exe: not the supported build (' + $b.Text + '); MirageNet supports ' + $script:SupportedBuildText + '.') }
    else { Write-Host 'Game exe: not a readable Windows executable.' }
    $m = Read-InstallManifest (Join-Path (Join-Path $Dir 'MirageNet') 'install.json')
    if ($m) { Write-Host ('MirageNet is installed (version ' + $m.version + ', build ' + $m.buildId + ').') }
    elseif (Test-Path -LiteralPath (Join-Path $Dir 'MirageNet.dll')) { Write-Host 'MirageNet.dll is there, but without an install record (installed by hand?).' }
    else { Write-Host 'MirageNet is not installed.' }
}
