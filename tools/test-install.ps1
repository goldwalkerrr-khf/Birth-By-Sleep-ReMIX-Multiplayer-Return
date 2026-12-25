# Install round-trip test for scripts\install.ps1 and scripts\uninstall.ps1, run against FAKE game folders that this
# script creates: each holds a dummy "exe" that is only a synthetic PE header carrying the supported (or, for the
# refusal cases, a wrong) timestamp and image size. No game files are needed or touched.
#   tools\test-install.ps1                    run every case (after scripts\build.ps1: it installs bin\MirageNet.dll)
#   tools\test-install.ps1 -WorkDir <dir>     work in <dir>, which must not exist yet (default: a new temp folder)
#   tools\test-install.ps1 -SkipBuildCases    skip the two cases that run the build themselves
#   tools\test-install.ps1 -Keep              keep the work folder for inspection
#   tools\test-install.ps1 -Part 1/4          only every fourth case; the four parts can run at the same time...
#   tools\test-install.ps1 -Part alone        ...and then the two cases that can't share the PC with others: one builds
#                                             into bin\, one starts a process named like the game
# The work folder is created by this script and removed at the end (unless -Keep). Exit code 0 = all cases passed.
param([string]$WorkDir, [switch]$SkipBuildCases, [switch]$Keep, [string]$Part = '1/1')

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$scripts = Join-Path $repo 'scripts'
. (Join-Path $scripts 'common.ps1')
$exeName = $script:GameExeName
$configName = "$exeName.config"
$builtDll = Join-Path (Join-Path $repo 'bin') 'MirageNet.dll'
$bcName = 'BouncyCastle.Cryptography.dll'
$builtBc = Join-Path (Join-Path $repo 'bin') $bcName
$loaderConfig = Join-Path (Join-Path $repo 'loader') $configName
if (-not (Test-Path -LiteralPath $builtDll)) { throw "bin\MirageNet.dll not found; run scripts\build.ps1 first." }
if (-not (Test-Path -LiteralPath $builtBc)) { throw "bin\$bcName not found; run scripts\build.ps1 first." }

if (-not $WorkDir) { $WorkDir = Join-Path ([System.IO.Path]::GetTempPath()) ('miragenet-test-install-' + [guid]::NewGuid().ToString('N').Substring(0, 8)) }
if (Test-Path -LiteralPath $WorkDir) { throw "The work folder $WorkDir already exists; pass a new one." }
New-Item -ItemType Directory $WorkDir | Out-Null
$WorkDir = (Resolve-Path -LiteralPath $WorkDir).Path

$script:alone = $Part -eq 'alone'
if ($script:alone) { $Part = '1/1' }
if ($Part -notmatch '^([1-9]\d?)/([1-9]\d?)$' -or [int]$Matches[1] -gt [int]$Matches[2]) { throw "-Part must look like 2/4 or be alone, not '$Part'." }
$script:partNumber = [int]$Matches[1]
$script:parts = [int]$Matches[2]
$script:cases = 0
$script:failed = 0
$script:passed = 0
function Check([string]$What, [bool]$Ok, [string]$Detail) {
    if ($Ok) { $script:passed++ } else { $script:failed++; Write-Host "    FAIL: $What $Detail" -ForegroundColor Red }
}
function Case([string]$Name, [scriptblock]$Body, [switch]$Alone) {
    if ($script:alone) { if (-not $Alone) { return } }
    elseif ($script:parts -gt 1 -and ($Alone -or ($script:cases++ % $script:parts) + 1 -ne $script:partNumber)) { return }
    $before = $script:failed
    Write-Host "- $Name"
    try { & $Body } catch { $script:failed++; Write-Host "    FAIL: unexpected error: $($_.Exception.Message)" -ForegroundColor Red }
    if ($script:failed -eq $before) { Write-Host '    ok' }
}

# Runs one of the scripts in this session and returns its output (all streams) and the error it stopped with, if any.
function Run([string]$Script, [hashtable]$Params) {
    $r = New-Object PSObject -Property @{ Output = ''; Error = $null }
    try { $r.Output = (& $Script @Params *>&1 | Out-String -Width 4096) }
    catch { $r.Error = $_.Exception.Message }
    return $r
}

# A dummy exe: an MZ stub pointing (e_lfanew at 0x3C) to a PE header with the given TimeDateStamp (PE + 8) and
# SizeOfImage (PE + 24 + 56). Nothing else in it.
function New-FakeExe([string]$Path, [uint32]$Stamp, [uint32]$Size) {
    $b = New-Object byte[] 512
    $b[0] = 0x4D; $b[1] = 0x5A
    [BitConverter]::GetBytes([int]0x80).CopyTo($b, 0x3C)
    $b[0x80] = 0x50; $b[0x81] = 0x45
    [BitConverter]::GetBytes([uint16]0x8664).CopyTo($b, 0x84)
    [BitConverter]::GetBytes($Stamp).CopyTo($b, 0x88)
    [BitConverter]::GetBytes([uint16]0xF0).CopyTo($b, 0x80 + 20)
    [BitConverter]::GetBytes([uint16]0x20B).CopyTo($b, 0x80 + 24)
    [BitConverter]::GetBytes($Size).CopyTo($b, 0x80 + 24 + 56)
    [System.IO.File]::WriteAllBytes($Path, $b)
}

# The supported build, read from the mod's own sources (src/Game/Addresses.cs).
$addresses = [System.IO.File]::ReadAllText((Join-Path $repo 'src/Game/Addresses.cs'))
$stampHex = [regex]::Match($addresses, 'PeTimeDateStamp\s*=\s*0x([0-9A-Fa-f]+)').Groups[1].Value
$sizeHex = [regex]::Match($addresses, 'PeSizeOfImage\s*=\s*0x([0-9A-Fa-f]+)').Groups[1].Value
$goodStamp = [Convert]::ToUInt32($stampHex, 16)
$goodSize = [Convert]::ToUInt32($sizeHex, 16)

$gameCount = 0
function New-Game([uint32]$Stamp = $goodStamp, [uint32]$Size = $goodSize) {
    $script:gameCount++
    $g = Join-Path $WorkDir ("game$($script:gameCount)")
    New-Item -ItemType Directory $g | Out-Null
    New-FakeExe (Join-Path $g $exeName) $Stamp $Size
    return $g
}

# Every file and folder under a game folder, with the files' SHA-256, as one string.
function Snapshot([string]$Dir) {
    $base = (Resolve-Path -LiteralPath $Dir).Path
    $lines = Get-ChildItem -LiteralPath $base -Recurse -Force | Sort-Object FullName | ForEach-Object {
        $rel = $_.FullName.Substring($base.Length).Replace('\', '/')
        if ($_.PSIsContainer) { "$rel/" } else { "$rel $(Get-Sha256 $_.FullName)" }
    }
    return ($lines -join "`n")
}

function Read-Manifest([string]$Game) { return (Get-Content -LiteralPath (Join-Path $Game 'MirageNet/install.json') -Raw | ConvertFrom-Json) }

# A fake Steam install: <name>\Steam (the Steam root, also a library) and the libraries <name>\LibA and <name>\LibB,
# all three listed in Steam\steamapps\libraryfolders.vdf the way Steam writes it (backslashes doubled, a nested
# "apps" block). The game folder, with a fake exe, is created in the libraries named in -GameIn ('Steam', 'LibA',
# 'LibB'). Returns the Steam root and the game folders, in library order.
function New-FakeSteam([string]$Name, [string[]]$GameIn, [switch]$NoVdf) {
    $base = Join-Path $WorkDir $Name
    $libs = [ordered]@{}
    foreach ($l in @('Steam', 'LibA', 'LibB')) {
        $libs[$l] = Join-Path $base $l
        New-Item -ItemType Directory -Force (Join-Path $libs[$l] 'steamapps') | Out-Null
    }
    $games = New-Object System.Collections.Generic.List[string]
    foreach ($l in $libs.Keys) {
        if ($GameIn -contains $l) {
            $g = Join-Path (Join-Path (Join-Path $libs[$l] 'steamapps') 'common') $script:GameFolderName
            New-Item -ItemType Directory -Force $g | Out-Null
            New-FakeExe (Join-Path $g $exeName) $goodStamp $goodSize
            $games.Add((Resolve-Path -LiteralPath $g).Path)
        }
    }
    if (-not $NoVdf) {
        $vdf = "`"libraryfolders`"`n{`n"
        $i = 0
        foreach ($l in $libs.Keys) {
            $vdf += "`t`"$i`"`n`t{`n`t`t`"path`"`t`t`"$($libs[$l].Replace('\', '\\'))`"`n`t`t`"label`"`t`t`"path`"`n"
            $vdf += "`t`t`"apps`"`n`t`t{`n`t`t`t`"2552430`"`t`t`"123456`"`n`t`t}`n`t}`n"
            $i++
        }
        $vdf += "}`n"
        [System.IO.File]::WriteAllText((Join-Path (Join-Path $libs['Steam'] 'steamapps') 'libraryfolders.vdf'), $vdf)
    }
    return New-Object PSObject -Property @{ Root = $libs['Steam']; Games = $games.ToArray() }
}

# The release ZIP, made by tools\release\make-package.ps1 and extracted: the two files at the root, the scripts in
# scripts\, no sources.
$testTag = 'v0.0.0-test'
$dist = Join-Path $WorkDir 'dist'
$null = & (Join-Path (Join-Path $PSScriptRoot 'release') 'make-package.ps1') -Tag $testTag -OutDir $dist *>&1
$zipPath = Join-Path $dist "MirageNet-$testTag.zip"
$package = Join-Path $WorkDir 'package'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $package)
$install = Join-Path (Join-Path $package 'scripts') 'install.ps1'
$uninstall = Join-Path (Join-Path $package 'scripts') 'uninstall.ps1'
$dllHash = Get-Sha256 $builtDll
$bcHash = Get-Sha256 $builtBc
$bcPin = [regex]::Match([System.IO.File]::ReadAllText((Join-Path $repo 'src/Core/Dependencies.cs')), 'BouncyCastleDllSha256\s*=\s*"([0-9a-f]{64})"').Groups[1].Value
$configHash = Get-Sha256 $loaderConfig
$foreignConfig = "<?xml version=`"1.0`"?>`r`n<configuration><!-- another mod's settings --></configuration>`r`n"

Case 'the installer checks the same exe build as src/Game/Addresses.cs' {
    Check 'Addresses.cs constants found' ($stampHex -and $sizeHex) ''
    Check 'TimeDateStamp' ($goodStamp -eq $script:SupportedTimeDateStamp) ('Addresses.cs 0x{0:X8}, scripts\common.ps1 0x{1:X8}' -f $goodStamp, $script:SupportedTimeDateStamp)
    Check 'SizeOfImage' ($goodSize -eq $script:SupportedSizeOfImage) ('Addresses.cs 0x{0:X8}, scripts\common.ps1 0x{1:X8}' -f $goodSize, $script:SupportedSizeOfImage)
    $g = New-Game
    $b = Get-ExeBuild (Join-Path $g $exeName)
    Check 'the fake exe reads as the supported build' ($b -and $b.Supported) ''
}

Case 'the installers pin the same BouncyCastle DLL as src/Core/Dependencies.cs' {
    Check 'pin found in Dependencies.cs' ($bcPin.Length -eq 64) ''
    Check 'scripts\common.ps1 has the same pin' ($script:BouncyCastleSha256 -eq $bcPin) "('$($script:BouncyCastleSha256)')"
    $sh = [System.IO.File]::ReadAllText((Join-Path $scripts 'common.sh'))
    Check 'scripts/common.sh has the same pin' ($sh -match ("(?m)^BOUNCYCASTLE_SHA256='" + $bcPin + "'")) ''
    Check 'the current pin is in the published list' ($script:BouncyCastlePublishedSha256 -contains $bcPin) ''
    $shList = @([regex]::Matches([regex]::Match($sh, '(?ms)^BOUNCYCASTLE_PUBLISHED_SHA256=\((.*?)^\)').Groups[1].Value, '[0-9a-f]{64}') | ForEach-Object { $_.Value } | Sort-Object)
    $psList = @($script:BouncyCastlePublishedSha256 | Sort-Object)
    Check 'common.sh and common.ps1 list the same published pins' ($shList.Count -gt 0 -and (($shList -join ',') -eq ($psList -join ','))) "($($shList -join ',') / $($psList -join ','))"
    Check 'bin\ holds the pinned DLL' ($bcHash -eq $bcPin) ''
}

Case 'the release ZIP holds the three files, the licence notice, the scripts and correct checksums' {
    Add-Type -AssemblyName System.IO.Compression
    $z = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
    try { $entries = @($z.Entries | ForEach-Object { $_.FullName } | Sort-Object) } finally { $z.Dispose() }
    $expected = @('INSTALL.txt', $configName, 'MirageNet.dll', $bcName, 'THIRD-PARTY-NOTICES.txt', 'LICENSE.txt', 'NOTICE.txt', 'SHA256SUMS.txt', 'VERSION.txt', 'install.cmd',
        'scripts/common.ps1', 'scripts/install.ps1', 'scripts/uninstall.ps1', 'uninstall.cmd',
        'scripts/common.sh', 'scripts/install.sh', 'scripts/uninstall.sh') | Sort-Object
    Check 'entries' (($entries -join '|') -eq ($expected -join '|')) ($entries -join ', ')
    Check 'the DLL is the built one' ((Get-Sha256 (Join-Path $package 'MirageNet.dll')) -eq $dllHash) ''
    Check 'BouncyCastle is the pinned DLL' ((Test-Path -LiteralPath (Join-Path $package $bcName)) -and (Get-Sha256 (Join-Path $package $bcName)) -eq $bcPin) ''
    if (Test-Path -LiteralPath (Join-Path $package 'THIRD-PARTY-NOTICES.txt')) {
        $notice = [System.IO.File]::ReadAllText((Join-Path $package 'THIRD-PARTY-NOTICES.txt'))
        Check 'the notice carries BouncyCastle''s MIT licence and its pin' ($notice -match 'Legion of the Bouncy Castle' -and $notice -match 'MIT' -and $notice.Contains($bcPin)) ''
    }
    $sums = @(Get-Content -LiteralPath (Join-Path $package 'SHA256SUMS.txt') | Where-Object { $_ })
    Check 'SHA256SUMS.txt lists every other file' ($sums.Count -eq $expected.Count - 1) "($($sums.Count))"
    foreach ($line in $sums) {
        $hash, $file = $line -split '  ', 2
        Check "checksum of $file" ((Get-Sha256 (Join-Path $package $file)) -eq $hash) ''
    }
    foreach ($sh in @('common.sh', 'install.sh', 'uninstall.sh')) {
        $text = [System.IO.File]::ReadAllText((Join-Path (Join-Path $package 'scripts') $sh))
        $source = [System.IO.File]::ReadAllText((Join-Path $scripts $sh)).Replace("`r", '')
        Check "scripts/$sh has LF line endings and matches the repository" (-not $text.Contains("`r") -and $text -eq $source) ''
    }
    Check 'VERSION.txt holds the tag' ((Get-Content -LiteralPath (Join-Path $package 'VERSION.txt') -TotalCount 1) -eq $testTag.Substring(1)) ''
    Check 'release notes written' ((Get-Content -LiteralPath (Join-Path $dist 'release-notes.md') -Raw) -match [regex]::Escape((Get-Sha256 $zipPath))) ''
}

Case 'install from a release package, and its install record' {
    $g = New-Game
    $r = Run $install @{ GameDir = $g }
    Check 'install succeeds' (-not $r.Error) $r.Error
    Check 'MirageNet.dll installed' ((Test-Path -LiteralPath (Join-Path $g 'MirageNet.dll')) -and (Get-Sha256 (Join-Path $g 'MirageNet.dll')) -eq $dllHash) ''
    Check 'config installed' ((Test-Path -LiteralPath (Join-Path $g $configName)) -and (Get-Sha256 (Join-Path $g $configName)) -eq $configHash) ''
    Check 'no temporary files left' (@(Get-ChildItem -LiteralPath $g -Recurse -Filter '*.miragenet-tmp').Count -eq 0) ''
    Check 'no backup made' (@(Get-ChildItem -LiteralPath $g -Filter '*.bak-*').Count -eq 0) ''
    $m = Read-Manifest $g
    $files = @($m.files)
    Check 'record format' ($m.format -eq 1) ''
    Check 'record lists three files' ($files.Count -eq 3) "($($files.Count))"
    Check 'BouncyCastle installed' ((Test-Path -LiteralPath (Join-Path $g $bcName)) -and (Get-Sha256 (Join-Path $g $bcName)) -eq $bcPin) ''
    Check 'record has the BouncyCastle hash' (@($files | Where-Object { $_.path -eq $bcName -and $_.sha256 -eq $bcPin }).Count -eq 1) ''
    Check 'record has the DLL hash' (@($files | Where-Object { $_.path -eq 'MirageNet.dll' -and $_.sha256 -eq $dllHash }).Count -eq 1) ''
    Check 'record has the config hash' (@($files | Where-Object { $_.path -eq $configName -and $_.sha256 -eq $configHash }).Count -eq 1) ''
    $id = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($builtDll).ProductVersion
    Check 'record has the build id' ($m.buildId -and $m.buildId -eq $id) "(record '$($m.buildId)', DLL '$id')"
    Check 'record says release package' ($m.installedFrom -eq 'release package' -and $m.version -eq $testTag.Substring(1)) "('$($m.installedFrom)', '$($m.version)')"
    Check 'record has no backup' ($null -eq $m.configBackup) ''
    $json = Get-Content -LiteralPath (Join-Path $g 'MirageNet/install.json') -Raw
    Check 'record has the install time' ($json -match '"installedAt":\s*"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ"') $json
    Check 'record has the exe build' ($m.gameExe.supported -eq $true -and $m.gameExe.timeDateStamp -eq ('0x{0:X8}' -f $goodStamp)) ''
    Check 'record holds no full paths' (-not $json.Contains($WorkDir)) ''
}

Case 'reinstall over itself, then uninstall' {
    $g = New-Game
    $r1 = Run $install @{ GameDir = $g }
    $r2 = Run $install @{ GameDir = $g }
    Check 'both installs succeed' (-not $r1.Error -and -not $r2.Error) "$($r1.Error) $($r2.Error)"
    Check 'no backup of our own config' (@(Get-ChildItem -LiteralPath $g -Filter '*.bak-*').Count -eq 0) ''
    Check 'record still lists three files' (@((Read-Manifest $g).files).Count -eq 3) ''
    $u = Run $uninstall @{ GameDir = $g }
    Check 'uninstall succeeds' (-not $u.Error) $u.Error
    Check 'only the exe is left' ((Snapshot $g) -eq "/$exeName $(Get-Sha256 (Join-Path $g $exeName))") (Snapshot $g)
    Check 'summary says the folder is as before' ($u.Output -match 'as it was before MirageNet was installed') $u.Output
}

Case 'an existing foreign config is backed up, then restored by uninstall' {
    $g = New-Game
    [System.IO.File]::WriteAllText((Join-Path $g $configName), $foreignConfig)
    $foreignHash = Get-Sha256 (Join-Path $g $configName)
    $before = Snapshot $g
    $r = Run $install @{ GameDir = $g }
    Check 'install succeeds' (-not $r.Error) $r.Error
    $baks = @(Get-ChildItem -LiteralPath $g -Filter '*.bak-*')
    Check 'one backup made' ($baks.Count -eq 1) "($($baks.Count))"
    if ($baks.Count -eq 1) {
        Check 'backup holds the foreign config' ((Get-Sha256 $baks[0].FullName) -eq $foreignHash) ''
        Check 'backup recorded' ((Read-Manifest $g).configBackup -eq $baks[0].Name) ''
    }
    Check 'config is now MirageNet''s' ((Get-Sha256 (Join-Path $g $configName)) -eq $configHash) ''
    $r2 = Run $install @{ GameDir = $g }
    Check 'a reinstall keeps the backup recorded' (-not $r2.Error -and $baks.Count -eq 1 -and (Read-Manifest $g).configBackup -eq $baks[0].Name) $r2.Error
    $u = Run $uninstall @{ GameDir = $g }
    Check 'uninstall succeeds' (-not $u.Error) $u.Error
    Check 'folder is back as before' ((Snapshot $g) -eq $before) (Snapshot $g)
    Check 'summary names the restore' ($u.Output -match 'Restored:') $u.Output
}

Case 'uninstall ignores a backup name in the record that points outside the game folder' {
    $g = New-Game
    $r = Run $install @{ GameDir = $g }
    Check 'install succeeds' (-not $r.Error) $r.Error
    $outside = Join-Path (Split-Path -Parent $g) ('outside-' + (Split-Path -Leaf $g) + '.txt')
    [System.IO.File]::WriteAllText($outside, 'not a config')
    $manifestFile = Join-Path $g 'MirageNet/install.json'
    $m = Get-Content -LiteralPath $manifestFile -Raw | ConvertFrom-Json
    $m.configBackup = '../' + (Split-Path -Leaf $outside)
    [System.IO.File]::WriteAllText($manifestFile, ($m | ConvertTo-Json -Depth 5))
    $u = Run $uninstall @{ GameDir = $g }
    Check 'uninstall succeeds' (-not $u.Error) $u.Error
    Check 'the outside file is untouched' ((Test-Path -LiteralPath $outside) -and ([System.IO.File]::ReadAllText($outside) -eq 'not a config')) ''
    Check 'no config was put in place' (-not (Test-Path -LiteralPath (Join-Path $g $configName))) ''
    Remove-Item -LiteralPath $outside -Force
}

Case 'a reinstall after the MirageNet folder was removed records the earlier backup again' {
    $g = New-Game
    [System.IO.File]::WriteAllText((Join-Path $g $configName), $foreignConfig)
    $before = Snapshot $g
    $null = Run $install @{ GameDir = $g }
    $bak = @(Get-ChildItem -LiteralPath $g -Filter '*.bak-*')[0].Name
    Move-Item -LiteralPath (Join-Path $g 'MirageNet') (Join-Path $WorkDir ('moved-data-' + (Split-Path -Leaf $g)))
    $r = Run $install @{ GameDir = $g }
    Check 'a reinstall without the MirageNet folder succeeds' (-not $r.Error) $r.Error
    Check 'the earlier backup is recorded again' ((Read-Manifest $g).configBackup -eq $bak) $r.Output
    Check 'no second backup made' (@(Get-ChildItem -LiteralPath $g -Filter '*.bak-*').Count -eq 1) ''
    $u = Run $uninstall @{ GameDir = $g }
    Check 'uninstall restores it' (-not $u.Error -and $u.Output -match 'Restored:') "$($u.Error) $($u.Output)"
    Check 'folder is back as before' ((Snapshot $g) -eq $before) (Snapshot $g)
    # A record that doesn't name the backup (as an earlier version's reinstall left it): the backup is listed as kept,
    # and the summary doesn't say the folder is as before. An older backup is there too: -RestoreBackup restores only
    # the newest, so only that one gets the hint, and a dry run (the record stays) gives none.
    $g2 = New-Game
    [System.IO.File]::WriteAllText((Join-Path $g2 $configName), $foreignConfig)
    $old2 = "$configName.bak-20200101-000000"
    [System.IO.File]::WriteAllText((Join-Path $g2 $old2), $foreignConfig)
    $before2 = Snapshot $g2
    $null = Run $install @{ GameDir = $g2 }
    $bak2 = @(Get-ChildItem -LiteralPath $g2 -Filter '*.bak-*' | Sort-Object Name -Descending)[0].Name
    Check 'install made a new backup next to the older one' ($bak2 -ne $old2) $bak2
    $manifestFile = Join-Path $g2 'MirageNet/install.json'
    $m = Get-Content -LiteralPath $manifestFile -Raw | ConvertFrom-Json
    $m.configBackup = $null
    [System.IO.File]::WriteAllText($manifestFile, ($m | ConvertTo-Json -Depth 5))
    $hint = "doesn't name, not restored; run uninstall.cmd -RestoreBackup to restore it)"
    $w2 = Run $uninstall @{ GameDir = $g2; WhatIf = $true }
    Check 'a dry run gives no -RestoreBackup hint' (-not $w2.Error -and $w2.Output -notmatch '-RestoreBackup') "$($w2.Error) $($w2.Output)"
    $u2 = Run $uninstall @{ GameDir = $g2 }
    Check 'an unrecorded backup is listed as kept' (-not $u2.Error -and (Test-Path -LiteralPath (Join-Path $g2 $bak2)) -and $u2.Output -match ('Kept:\s+' + [regex]::Escape($bak2))) "$($u2.Error) $($u2.Output)"
    Check 'the older unrecorded backup is listed as kept too' ($u2.Output -match ('Kept:\s+' + [regex]::Escape($old2))) $u2.Output
    Check 'the summary does not say the folder is as before' ($u2.Output -notmatch 'as it was before') $u2.Output
    Check 'says how to restore the newest one' ($u2.Output.Contains("$bak2 (backup the install record $hint")) $u2.Output
    Check 'no hint for the older one' (-not $u2.Output.Contains("$old2 (backup the install record $hint")) $u2.Output
    $u3 = Run $uninstall @{ GameDir = $g2; RestoreBackup = $true }
    Check '-RestoreBackup then restores it' (-not $u3.Error -and (Snapshot $g2) -eq $before2) "$($u3.Error) $(Snapshot $g2)"
}

Case '-WhatIf changes nothing' {
    $g = New-Game
    [System.IO.File]::WriteAllText((Join-Path $g $configName), $foreignConfig)
    $before = Snapshot $g
    $r = Run $install @{ GameDir = $g; WhatIf = $true }
    Check 'install -WhatIf succeeds' (-not $r.Error) $r.Error
    Check 'install -WhatIf lists the changes' ($r.Output -match 'What if: back up' -and $r.Output -match 'What if: add MirageNet.dll' -and $r.Output -match ('What if: add ' + [regex]::Escape($bcName))) $r.Output
    Check 'install -WhatIf changed nothing' ((Snapshot $g) -eq $before) ''
    $null = Run $install @{ GameDir = $g }
    $installed = Snapshot $g
    $u = Run $uninstall @{ GameDir = $g; WhatIf = $true; Purge = $true }
    Check 'uninstall -WhatIf succeeds' (-not $u.Error) $u.Error
    Check 'uninstall -WhatIf lists the changes' ($u.Output -match 'What if: remove MirageNet.dll' -and $u.Output -match ('What if: remove ' + [regex]::Escape($bcName)) -and $u.Output -match 'What if: restore') $u.Output
    Check 'uninstall -WhatIf changed nothing' ((Snapshot $g) -eq $installed) ''
}

Case 'a wrong exe build is refused; -Force installs anyway' {
    $g = New-Game ($goodStamp + 1) $goodSize
    $before = Snapshot $g
    $r = Run $install @{ GameDir = $g }
    Check 'refused' ([bool]$r.Error) ''
    Check 'message names the supported build' ($r.Error -match '15194255' -and $r.Error -match 'July 2024' -and $r.Error -match 'Epic') $r.Error
    Check 'nothing changed' ((Snapshot $g) -eq $before) ''
    $r2 = Run $install @{ GameDir = $g; Force = $true }
    Check '-Force installs' (-not $r2.Error -and (Test-Path -LiteralPath (Join-Path $g 'MirageNet.dll'))) $r2.Error
    Check 'record marks the exe unsupported' ((Read-Manifest $g).gameExe.supported -eq $false) ''
    $g2 = New-Game
    [System.IO.File]::WriteAllText((Join-Path $g2 $exeName), 'not an exe')
    Check 'a file that is not an exe is refused' ([bool](Run $install @{ GameDir = $g2 }).Error) ''
    $g3 = Join-Path $WorkDir 'no-game-here'
    New-Item -ItemType Directory $g3 | Out-Null
    $r3 = Run $install @{ GameDir = $g3 }
    Check 'a folder without the exe is refused' ($r3.Error -match 'does not contain') $r3.Error
}

Case 'uninstall keeps a MirageNet.dll that does not match the record' {
    $g = New-Game
    $null = Run $install @{ GameDir = $g }
    $dll = Join-Path $g 'MirageNet.dll'
    $s = [System.IO.File]::Open($dll, 'Append'); $s.WriteByte(0); $s.Dispose()
    $u = Run $uninstall @{ GameDir = $g }
    Check 'uninstall succeeds' (-not $u.Error) $u.Error
    Check 'DLL kept' (Test-Path -LiteralPath $dll) ''
    Check 'config removed' (-not (Test-Path -LiteralPath (Join-Path $g $configName))) ''
    Check 'summary names the kept DLL' ($u.Output -match 'Kept:\s+MirageNet.dll') $u.Output
    Check 'no "as before" claim' ($u.Output -notmatch 'as it was before') $u.Output
}

Case 'uninstall keeps a BouncyCastle DLL that does not match the record' {
    $g = New-Game
    $null = Run $install @{ GameDir = $g }
    $bc = Join-Path $g $bcName
    $s = [System.IO.File]::Open($bc, 'Append'); $s.WriteByte(0); $s.Dispose()
    $u = Run $uninstall @{ GameDir = $g }
    Check 'uninstall succeeds' (-not $u.Error) $u.Error
    Check 'BouncyCastle kept' (Test-Path -LiteralPath $bc) ''
    Check 'MirageNet.dll removed' (-not (Test-Path -LiteralPath (Join-Path $g 'MirageNet.dll'))) ''
    Check 'summary names the kept DLL' ($u.Output -match ('Kept:\s+' + [regex]::Escape($bcName))) $u.Output
    Check 'no "as before" claim' ($u.Output -notmatch 'as it was before') $u.Output
}

Case 'a BouncyCastle DLL that an older install did not record is kept' {
    $g = New-Game
    $null = Run $install @{ GameDir = $g }
    $manifestFile = Join-Path $g 'MirageNet/install.json'
    $m = Get-Content -LiteralPath $manifestFile -Raw | ConvertFrom-Json
    $m.files = @(@($m.files) | Where-Object { $_.path -ne $bcName })
    [System.IO.File]::WriteAllText($manifestFile, ($m | ConvertTo-Json -Depth 5))
    $u = Run $uninstall @{ GameDir = $g }
    Check 'uninstall succeeds' (-not $u.Error) $u.Error
    Check 'BouncyCastle kept' (Test-Path -LiteralPath (Join-Path $g $bcName)) ''
    Check 'summary names it' ($u.Output -match ('Kept:\s+' + [regex]::Escape($bcName))) $u.Output
}

Case 'an existing BouncyCastle DLL: a different one stops the install; the pinned one is kept and left by uninstall' {
    $g = New-Game
    [System.IO.File]::WriteAllText((Join-Path $g $bcName), 'another mod''s copy')
    $before = Snapshot $g
    $r = Run $install @{ GameDir = $g }
    Check 'a different existing DLL stops the install' ($r.Error -match 'already there' -and $r.Error -match 'Nothing was changed') $r.Error
    Check 'nothing changed, the other DLL not overwritten' ((Snapshot $g) -eq $before) ''
    $g2 = New-Game
    Copy-Item -LiteralPath (Join-Path $package $bcName) (Join-Path $g2 $bcName)
    $r2 = Run $install @{ GameDir = $g2 }
    Check 'install over the pinned DLL succeeds' (-not $r2.Error) $r2.Error
    $entry = @((Read-Manifest $g2).files) | Where-Object { $_.path -eq $bcName } | Select-Object -First 1
    Check 'the record marks it pre-existing' ($entry -and $entry.preExisting -eq $true) ''
    $r3 = Run $install @{ GameDir = $g2 }
    Check 'reinstall succeeds' (-not $r3.Error) $r3.Error
    $entry = @((Read-Manifest $g2).files) | Where-Object { $_.path -eq $bcName } | Select-Object -First 1
    Check 'the mark survives the reinstall' ($entry -and $entry.preExisting -eq $true) ''
    $u = Run $uninstall @{ GameDir = $g2 }
    Check 'uninstall succeeds' (-not $u.Error) $u.Error
    Check 'the pre-existing DLL is left' ((Test-Path -LiteralPath (Join-Path $g2 $bcName)) -and (Get-Sha256 (Join-Path $g2 $bcName)) -eq $bcPin) ''
    Check 'MirageNet.dll removed' (-not (Test-Path -LiteralPath (Join-Path $g2 'MirageNet.dll'))) ''
    Check 'summary names the kept DLL' ($u.Output -match ('Kept:\s+' + [regex]::Escape($bcName))) $u.Output
}

Case 'a hand install or a recorded older pin: the BouncyCastle DLL is MirageNet''s own and is replaced' {
    # A hand install (INSTALL.txt step b: MirageNet.dll and the pinned BouncyCastle DLL copied, no record), then the
    # install script: the file is one of MirageNet's published pins, so it is MirageNet's own, recorded without
    # preExisting, and uninstall removes it.
    $g = New-Game
    foreach ($f in @('MirageNet.dll', $bcName)) { Copy-Item -LiteralPath (Join-Path $package $f) (Join-Path $g $f) }
    $r = Run $install @{ GameDir = $g }
    Check 'install over a hand install succeeds' (-not $r.Error) $r.Error
    $entry = @((Read-Manifest $g).files) | Where-Object { $_.path -eq $bcName } | Select-Object -First 1
    Check 'the hand-installed DLL is recorded as MirageNet''s own' ($entry -and -not $entry.preExisting) ''
    $u = Run $uninstall @{ GameDir = $g }
    Check 'uninstall removes both DLLs' (-not (Test-Path -LiteralPath (Join-Path $g $bcName)) -and -not (Test-Path -LiteralPath (Join-Path $g 'MirageNet.dll'))) $u.Output
    # A hand install of an older release whose pin is in the published list: replaced by the current pin.
    $oldPackage = Join-Path $WorkDir 'package-old-pin'
    Copy-Item -LiteralPath $package $oldPackage -Recurse
    $g2 = New-Game
    Copy-Item -LiteralPath (Join-Path $package 'MirageNet.dll') (Join-Path $g2 'MirageNet.dll')
    [System.IO.File]::WriteAllText((Join-Path $g2 $bcName), 'an older release pin')
    $oldHash = Get-Sha256 (Join-Path $g2 $bcName)
    $commonPath = Join-Path (Join-Path $oldPackage 'scripts') 'common.ps1'
    $common = [System.IO.File]::ReadAllText($commonPath)
    $common = $common.Replace('$script:BouncyCastlePublishedSha256 = @(', ('$script:BouncyCastlePublishedSha256 = @(' + [Environment]::NewLine + "    '$oldHash'"))
    [System.IO.File]::WriteAllText($commonPath, $common)
    $r2 = Run (Join-Path (Join-Path $oldPackage 'scripts') 'install.ps1') @{ GameDir = $g2 }
    Check 'install over an older hand install (a published pin) succeeds' (-not $r2.Error) $r2.Error
    Check 'the old pin is replaced by the new one' ((Get-Sha256 (Join-Path $g2 $bcName)) -eq $bcPin) ''
    $entry = @((Read-Manifest $g2).files) | Where-Object { $_.path -eq $bcName } | Select-Object -First 1
    Check 'and recorded as MirageNet''s own' ($entry -and -not $entry.preExisting) ''
    # An upgrade from a scripted install of an older release (its record lists the old pin, the file matches it):
    # replaced as well.
    $g3 = New-Game
    $r3 = Run $install @{ GameDir = $g3 }
    Check 'first install succeeds' (-not $r3.Error) $r3.Error
    [System.IO.File]::WriteAllText((Join-Path $g3 $bcName), 'an older release pin')
    $recPath = Join-Path $g3 'MirageNet/install.json'
    $text = [System.IO.File]::ReadAllText($recPath).Replace($bcPin, (Get-Sha256 (Join-Path $g3 $bcName)))
    [System.IO.File]::WriteAllText($recPath, $text)
    $r4 = Run $install @{ GameDir = $g3 }
    Check 'upgrade over an older pin succeeds' (-not $r4.Error) $r4.Error
    Check 'the upgrade replaces the old pin' ((Get-Sha256 (Join-Path $g3 $bcName)) -eq $bcPin) ''
}

Case 'a BouncyCastle DLL that is not provably MirageNet''s stops the install, even next to MirageNet.dll' {
    # MirageNet.dll there (a hand install) next to another mod's BouncyCastle DLL (not a published pin): the install
    # stops and changes nothing; the other DLL is neither overwritten nor moved.
    $g = New-Game
    Copy-Item -LiteralPath (Join-Path $package 'MirageNet.dll') (Join-Path $g 'MirageNet.dll')
    [System.IO.File]::WriteAllText((Join-Path $g $bcName), 'another mod''s copy')
    $before = Snapshot $g
    $r = Run $install @{ GameDir = $g }
    Check 'MirageNet.dll and a foreign DLL: the install stops' ($r.Error -match 'already there' -and $r.Error -match 'Nothing was changed') $r.Error
    Check 'nothing changed' ((Snapshot $g) -eq $before) ''
    # An install record from before BouncyCastle (no entry for it) and another mod's DLL: the same.
    $g2 = New-Game
    $null = Run $install @{ GameDir = $g2 }
    $manifestFile = Join-Path $g2 'MirageNet/install.json'
    $m = Get-Content -LiteralPath $manifestFile -Raw | ConvertFrom-Json
    $m.files = @(@($m.files) | Where-Object { $_.path -ne $bcName })
    [System.IO.File]::WriteAllText($manifestFile, ($m | ConvertTo-Json -Depth 5))
    [System.IO.File]::WriteAllText((Join-Path $g2 $bcName), 'another mod''s copy')
    $before = Snapshot $g2
    $r2 = Run $install @{ GameDir = $g2 }
    Check 'an old record without the DLL and a foreign DLL: the install stops' ($r2.Error -match 'already there' -and $r2.Error -match 'Nothing was changed') $r2.Error
    Check 'nothing changed' ((Snapshot $g2) -eq $before) ''
    # The record lists the DLL as MirageNet's, but the file has changed since: the same.
    $g3 = New-Game
    $null = Run $install @{ GameDir = $g3 }
    $s = [System.IO.File]::Open((Join-Path $g3 $bcName), 'Append'); $s.WriteByte(0); $s.Dispose()
    $before = Snapshot $g3
    $r3 = Run $install @{ GameDir = $g3 }
    Check 'a recorded DLL whose hash changed: the install stops' ($r3.Error -match 'already there' -and $r3.Error -match 'Nothing was changed') $r3.Error
    Check 'nothing changed' ((Snapshot $g3) -eq $before) ''
    # Without MirageNet.dll and without a record: another mod's file stops the install.
    $g4 = New-Game
    [System.IO.File]::WriteAllText((Join-Path $g4 $bcName), 'an older release pin')
    $r4 = Run $install @{ GameDir = $g4 }
    Check 'a foreign DLL without MirageNet still stops the install' ($r4.Error -match 'already there') $r4.Error
}

Case 'a release package without the pinned BouncyCastle DLL is refused before any change' {
    $broken = Join-Path $WorkDir 'package-no-bc'
    New-Item -ItemType Directory $broken | Out-Null
    Copy-Item -LiteralPath (Join-Path $package 'scripts') (Join-Path $broken 'scripts') -Recurse
    foreach ($f in @('MirageNet.dll', $configName, 'VERSION.txt')) { Copy-Item -LiteralPath (Join-Path $package $f) (Join-Path $broken $f) }
    $g = New-Game
    $before = Snapshot $g
    $r = Run (Join-Path (Join-Path $broken 'scripts') 'install.ps1') @{ GameDir = $g }
    Check 'install refused' ($r.Error -match [regex]::Escape($bcName)) $r.Error
    Check 'nothing changed' ((Snapshot $g) -eq $before) ''
    [System.IO.File]::WriteAllText((Join-Path $broken $bcName), 'not the pinned file')
    $r2 = Run (Join-Path (Join-Path $broken 'scripts') 'install.ps1') @{ GameDir = $g }
    Check 'a wrong file is refused too' ($r2.Error -match 'SHA-256') $r2.Error
    Check 'still nothing changed' ((Snapshot $g) -eq $before) ''
}

Case 'uninstall without an install record (manual install)' {
    $g = New-Game
    Copy-Item -LiteralPath $builtDll (Join-Path $g 'MirageNet.dll')
    Copy-Item -LiteralPath $builtBc (Join-Path $g $bcName)
    Copy-Item -LiteralPath $loaderConfig (Join-Path $g $configName)
    [System.IO.File]::WriteAllText((Join-Path $g "$configName.bak-20240101-000000"), $foreignConfig)
    $u = Run $uninstall @{ GameDir = $g }
    Check 'uninstall succeeds' (-not $u.Error) $u.Error
    Check 'MirageNet assembly removed' (-not (Test-Path -LiteralPath (Join-Path $g 'MirageNet.dll'))) ''
    Check 'the pinned BouncyCastle DLL removed' (-not (Test-Path -LiteralPath (Join-Path $g $bcName))) ''
    Check 'loader config removed' (-not (Test-Path -LiteralPath (Join-Path $g $configName))) ''
    Check 'backup not restored without -RestoreBackup, and said so' ((Test-Path -LiteralPath (Join-Path $g "$configName.bak-20240101-000000")) -and $u.Output -match '-RestoreBackup') $u.Output
    $u2 = Run $uninstall @{ GameDir = $g; RestoreBackup = $true }
    Check '-RestoreBackup restores it' (-not $u2.Error -and (Test-Path -LiteralPath (Join-Path $g $configName)) -and -not (Test-Path -LiteralPath (Join-Path $g "$configName.bak-20240101-000000"))) $u2.Error
    $g2 = New-Game
    [System.IO.File]::WriteAllText((Join-Path $g2 'MirageNet.dll'), 'some other file')
    [System.IO.File]::WriteAllText((Join-Path $g2 $bcName), 'another mod''s copy')
    [System.IO.File]::WriteAllText((Join-Path $g2 $configName), $foreignConfig)
    $u3 = Run $uninstall @{ GameDir = $g2 }
    Check 'a DLL that is not MirageNet is kept' (-not $u3.Error -and (Test-Path -LiteralPath (Join-Path $g2 'MirageNet.dll'))) $u3.Error
    Check 'a foreign config is kept' (Test-Path -LiteralPath (Join-Path $g2 $configName)) ''
    Check 'a BouncyCastle DLL that is not the pinned one is kept' (Test-Path -LiteralPath (Join-Path $g2 $bcName)) ''
    # The pinned file with no MirageNet.dll next to it (removed by hand, or another mod's copy): kept, as install does.
    $g3 = New-Game
    Copy-Item -LiteralPath $builtBc (Join-Path $g3 $bcName)
    $u4 = Run $uninstall @{ GameDir = $g3 }
    Check 'the pinned BouncyCastle DLL without MirageNet.dll is kept' (-not $u4.Error -and (Test-Path -LiteralPath (Join-Path $g3 $bcName)) -and $u4.Output -match 'Kept:\s+BouncyCastle\.Cryptography\.dll') "$($u4.Error) $($u4.Output)"
    # Next to a MirageNet.dll that is not MirageNet's: kept too.
    $g4 = New-Game
    [System.IO.File]::WriteAllText((Join-Path $g4 'MirageNet.dll'), 'some other file')
    Copy-Item -LiteralPath $builtBc (Join-Path $g4 $bcName)
    $u5 = Run $uninstall @{ GameDir = $g4 }
    Check 'the pinned BouncyCastle DLL next to a foreign MirageNet.dll is kept' (-not $u5.Error -and (Test-Path -LiteralPath (Join-Path $g4 $bcName)) -and (Test-Path -LiteralPath (Join-Path $g4 'MirageNet.dll'))) "$($u5.Error) $($u5.Output)"
}

Case 'settings and logs are kept unless -Purge' {
    $g = New-Game
    $null = Run $install @{ GameDir = $g }
    New-Item -ItemType Directory (Join-Path $g 'MirageNet/logs') | Out-Null
    [System.IO.File]::WriteAllText((Join-Path $g 'MirageNet/MirageNet.ini'), "[test]`r`n")
    [System.IO.File]::WriteAllText((Join-Path $g 'MirageNet/logs/MirageNet.log'), "log`r`n")
    $u = Run $uninstall @{ GameDir = $g }
    Check 'settings kept' (Test-Path -LiteralPath (Join-Path $g 'MirageNet/MirageNet.ini')) $u.Error
    Check 'install record removed' (-not (Test-Path -LiteralPath (Join-Path $g 'MirageNet/install.json'))) ''
    Check 'summary names the kept folder' ($u.Output -match 'Kept:\s+MirageNet') $u.Output
    $null = Run $install @{ GameDir = $g }
    $u2 = Run $uninstall @{ GameDir = $g; Purge = $true }
    Check '-Purge succeeds' (-not $u2.Error) $u2.Error
    Check '-Purge removes MirageNet\' (-not (Test-Path -LiteralPath (Join-Path $g 'MirageNet'))) ''
    Check 'only the exe is left' ((Snapshot $g) -eq "/$exeName $(Get-Sha256 (Join-Path $g $exeName))") (Snapshot $g)
}

Case '-Purge removes a link in MirageNet\ (or MirageNet\ itself as a link), never what it points to' {
    # A junction on Windows (no admin rights needed), a symbolic link elsewhere.
    $linkType = 'SymbolicLink'
    if ($env:OS -eq 'Windows_NT') { $linkType = 'Junction' }
    $g = New-Game
    $null = Run $install @{ GameDir = $g }
    $outside = Join-Path $WorkDir ('outside-' + (Split-Path -Leaf $g))
    New-Item -ItemType Directory $outside | Out-Null
    [System.IO.File]::WriteAllText((Join-Path $outside 'keep.txt'), 'outside data')
    $null = New-Item -ItemType $linkType -Path (Join-Path $g 'MirageNet/research') -Target $outside
    $u = Run $uninstall @{ GameDir = $g; Purge = $true }
    Check '-Purge succeeds' (-not $u.Error) $u.Error
    Check '-Purge removes MirageNet\' (-not (Test-Path -LiteralPath (Join-Path $g 'MirageNet'))) ''
    Check 'the folder a link inside it points to is untouched' ((Test-Path -LiteralPath (Join-Path $outside 'keep.txt')) -and [System.IO.File]::ReadAllText((Join-Path $outside 'keep.txt')) -eq 'outside data') ''
    $g2 = New-Game
    $outside2 = Join-Path $WorkDir ('outside-' + (Split-Path -Leaf $g2))
    New-Item -ItemType Directory $outside2 | Out-Null
    [System.IO.File]::WriteAllText((Join-Path $outside2 'keep.txt'), 'outside data')
    $null = New-Item -ItemType $linkType -Path (Join-Path $g2 'MirageNet') -Target $outside2
    $r2 = Run $install @{ GameDir = $g2 }
    Check 'install into a linked MirageNet\ succeeds' (-not $r2.Error) $r2.Error
    $u2 = Run $uninstall @{ GameDir = $g2; Purge = $true }
    Check '-Purge of a linked MirageNet\ succeeds' (-not $u2.Error) $u2.Error
    Check 'the link is removed' (-not (Test-Path -LiteralPath (Join-Path $g2 'MirageNet'))) ''
    Check 'the folder it points to is untouched' ((Test-Path -LiteralPath (Join-Path $outside2 'keep.txt')) -and [System.IO.File]::ReadAllText((Join-Path $outside2 'keep.txt')) -eq 'outside data') ''
}

Case 'only backup names the installer makes are accepted from an install record' {
    $stamp = '20240101-000000'
    foreach ($n in @("$configName.bak-$stamp", "$configName.bak-$stamp-2", "$configName.bak-$stamp-15")) {
        Check "accepts '$n'" (Test-BackupName $n) ''
    }
    foreach ($n in @('', "../$configName.bak-$stamp", "sub/$configName.bak-$stamp", "sub\$configName.bak-$stamp",
            "/tmp/$configName.bak-$stamp", "C:\$configName.bak-$stamp", "$configName.bak-2024", "$configName.bak-$stamp-",
            "$configName.bak-$stamp/../x", "other.exe.config.bak-$stamp", "$configName.bak-$stamp.txt")) {
        Check "refuses '$n'" (-not (Test-BackupName $n)) ''
    }
    # A second backup in the same second gets a "-2" suffix; uninstall must still restore it.
    $g = New-Game
    [System.IO.File]::WriteAllText((Join-Path $g $configName), $foreignConfig)
    $before = Snapshot $g
    $null = Run $install @{ GameDir = $g }
    $bak = @(Get-ChildItem -LiteralPath $g -Filter '*.bak-*')[0]
    $renamed = "$configName.bak-$stamp-2"
    Rename-Item -LiteralPath $bak.FullName $renamed
    $manifestFile = Join-Path $g 'MirageNet/install.json'
    $m = Get-Content -LiteralPath $manifestFile -Raw | ConvertFrom-Json
    $m.configBackup = $renamed
    [System.IO.File]::WriteAllText($manifestFile, ($m | ConvertTo-Json -Depth 5))
    $u = Run $uninstall @{ GameDir = $g }
    Check 'a "-2" backup is restored' (-not $u.Error -and $u.Output -match 'Restored:') "$($u.Error) $($u.Output)"
    Check 'folder is back as before' ((Snapshot $g) -eq $before) (Snapshot $g)
}

Case 'Steam library folders are read from libraryfolders.vdf' {
    $text = "`"libraryfolders`"`n{`n`t`"0`"`n`t{`n`t`t`"path`"`t`t`"C:\\Program Files (x86)\\Steam`"`n" +
        "`t`t`"label`"`t`t`"path`"`n`t`t`"apps`"`n`t`t{`n`t`t`t`"2552430`"`t`t`"123`"`n`t`t}`n`t}`n" +
        "`t`"1`" { `"path`" `"D:\\Games\\My \`"Steam\`" Library`" `"contentid`" `"9`" }`n}`n"
    $p = @(Get-SteamLibraryPaths $text)
    Check 'two libraries' ($p.Count -eq 2) ($p -join ' | ')
    Check 'the first library, backslashes undoubled' ($p[0] -eq 'C:\Program Files (x86)\Steam') "'$($p[0])'"
    Check 'the second library, quotes unescaped' ($p.Count -eq 2 -and $p[1] -eq 'D:\Games\My "Steam" Library') "'$($p[1])'"
    $old = "`"LibraryFolders`"`n{`n`t`"TimeNextStatsReport`"`t`t`"1700000000`"`n`t`"ContentStatsID`"`t`t`"-1`"`n`t`"1`"`t`t`"E:\\SteamLibrary`"`n}`n"
    $p = @(Get-SteamLibraryPaths $old)
    Check 'the old format (numbered keys)' ($p.Count -eq 1 -and $p[0] -eq 'E:\SteamLibrary') ($p -join ' | ')
    Check 'empty text: no libraries' (@(Get-SteamLibraryPaths '').Count -eq 0) ''
    Check 'not a vdf: no libraries' (@(Get-SteamLibraryPaths 'path = C:\Steam').Count -eq 0) ''
}

Case 'the game is found in every library of a fake Steam root' {
    $s = New-FakeSteam 'steam-two' @('LibA', 'LibB')
    $c = @(Get-GameCandidates -SteamRoot $s.Root)
    Check 'both libraries, in vdf order' (($c -join '|') -eq ($s.Games -join '|')) ($c -join ' | ')
    $s1 = New-FakeSteam 'steam-root-only' @('Steam') -NoVdf
    $c = @(Get-GameCandidates -SteamRoot $s1.Root)
    Check 'without libraryfolders.vdf: the Steam root itself' (($c -join '|') -eq ($s1.Games -join '|')) ($c -join ' | ')
    $s2 = New-FakeSteam 'steam-dup' @('Steam', 'LibB')
    $c = @(Get-GameCandidates -SteamRoot $s2.Root)
    Check 'the Steam root, also listed in the vdf, counts once' (($c -join '|') -eq ($s2.Games -join '|')) ($c -join ' | ')
    $s0 = New-FakeSteam 'steam-none' @()
    Check 'no game: no candidates' (@(Get-GameCandidates -SteamRoot $s0.Root).Count -eq 0) ''
    Check 'a missing Steam root: no candidates' (@(Get-GameCandidates -SteamRoot (Join-Path $WorkDir 'no-steam')).Count -eq 0) ''
    $env:MIRAGENET_STEAM_ROOT = $s.Root
    try {
        $all = @(Get-GameDirCandidates -RepoRoot $null)
        Check 'MIRAGENET_STEAM_ROOT is searched' (($all -join '|') -eq ($s.Games -join '|')) ($all -join ' | ')
        $f = Find-GameDir -Explicit $null -RepoRoot $null
        Check 'Find-GameDir takes the first one' ($f -eq $s.Games[0]) $f
        $env:MIRAGENET_STEAM_ROOT = $s0.Root
        $e = $null
        try { $null = Find-GameDir -Explicit $null -RepoRoot $null } catch { $e = $_.Exception.Message }
        Check 'Find-GameDir without a game says how to pass it' ($e -match '-GameDir') $e
    }
    finally { Remove-Item Env:MIRAGENET_STEAM_ROOT -ErrorAction SilentlyContinue }
}

# Runs the guided mode with scripted answers (as if typed); $null (no more answers) works like closing the console.
function Guided([string[]]$Answers) {
    $script:answers = New-Object System.Collections.Queue
    foreach ($a in $Answers) { $script:answers.Enqueue($a) }
    $script:prompts = New-Object System.Collections.Generic.List[string]
    $ask = {
        param([string]$Prompt)
        $script:prompts.Add($Prompt)
        if ($script:answers.Count -gt 0) { return $script:answers.Dequeue() }
        return $null
    }
    $r = New-Object PSObject -Property @{ Output = ''; Error = $null; Prompts = @() }
    try { $r.Output = (Invoke-Guided -ScriptsDir (Join-Path $package 'scripts') -RepoRoot $package -Ask $ask *>&1 | Out-String -Width 4096) }
    catch { $r.Error = $_.Exception.Message }
    $r.Prompts = $script:prompts.ToArray()
    return $r
}
# Console output may be wrapped at the window width (Windows PowerShell does), splitting a long path across
# lines; compare with all white space removed.
function OutputHas([string]$Output, [string]$Text) { return ($Output -replace '\s', '').Contains(($Text -replace '\s', '')) }
function YesNoAsked($R) { return @($R.Prompts | Where-Object { $_ -match 'y/N' }).Count }

Case 'guided mode: menu, game choice, plan, then yes or no' {
    $s = New-FakeSteam 'guided' @('LibA', 'LibB')
    $env:MIRAGENET_STEAM_ROOT = $s.Root
    try {
        $before = Snapshot $s.Games[1]
        $r = Guided @('1', '2', 'n')
        Check 'no error' (-not $r.Error) $r.Error
        Check 'menu shown' ($r.Output -match 'Install' -and $r.Output -match 'Uninstall' -and $r.Output -match 'Check only' -and $r.Output -match 'Quit') $r.Output
        Check 'both games listed' ((OutputHas $r.Output $s.Games[0]) -and (OutputHas $r.Output $s.Games[1])) $r.Output
        Check 'the plan is shown' ($r.Output -match 'What if: add MirageNet.dll') $r.Output
        Check 'asked y/N once' ((YesNoAsked $r) -eq 1) ($r.Prompts -join ' | ')
        Check '"n" changes nothing' ((Snapshot $s.Games[1]) -eq $before) ''
        $r = Guided @('1', '2')
        Check 'closing the console at the question changes nothing' ((Snapshot $s.Games[1]) -eq $before) $r.Output
        $r = Guided @('1', '2', 'x')
        Check 'any other answer changes nothing' ((Snapshot $s.Games[1]) -eq $before) $r.Output
        $r = Guided @('', '2', '')
        Check 'Enter in the menu and Enter at the question install into the chosen game' ((Test-Path -LiteralPath (Join-Path $s.Games[1] 'MirageNet.dll')) -and
            -not (Test-Path -LiteralPath (Join-Path $s.Games[0] 'MirageNet.dll'))) $r.Output
        Check 'the summary is shown' ($r.Output -match 'MirageNet installed into') $r.Output
        $installed = Snapshot $s.Games[1]
        $r = Guided @('3', '2')
        Check 'check only names the exe build' ($r.Output -match 'supported build') $r.Output
        Check 'check only reports the install' ($r.Output -match 'MirageNet is installed') $r.Output
        Check 'check only asks no y/N' ((YesNoAsked $r) -eq 0) ($r.Prompts -join ' | ')
        Check 'check only changes nothing' ((Snapshot $s.Games[1]) -eq $installed) ''
        $r = Guided @('2', '2', '')
        Check 'Enter does not uninstall' ((Snapshot $s.Games[1]) -eq $installed) $r.Output
        $r = Guided @('1', '2', 'y')
        Check '"y" installs again' (-not $r.Error -and $r.Output -match 'MirageNet installed into') $r.Output
        $r = Guided @('2', '2', 'y')
        Check 'uninstall shows its plan' ($r.Output -match 'What if: remove MirageNet.dll') $r.Output
        Check 'uninstall removes it' (-not $r.Error -and -not (Test-Path -LiteralPath (Join-Path $s.Games[1] 'MirageNet.dll'))) $r.Output
        $r = Guided @('q')
        Check 'Q quits after one question' (-not $r.Error -and $r.Prompts.Count -eq 1) ($r.Prompts -join ' | ')
        $r = Guided @()
        Check 'no input (closed console) quits' (-not $r.Error -and $r.Prompts.Count -eq 1) ($r.Prompts -join ' | ')
        $r = Guided @('7', 'q')
        Check 'an unknown choice asks again' ($r.Prompts.Count -eq 2) ($r.Prompts -join ' | ')
        $r = Guided @('1', '9', 'q')
        Check 'an unknown game number asks again, then quits' ($r.Prompts.Count -eq 3 -and (YesNoAsked $r) -eq 0) ($r.Prompts -join ' | ')
    }
    finally { Remove-Item Env:MIRAGENET_STEAM_ROOT -ErrorAction SilentlyContinue }
}

Case 'guided mode: no game found asks for the folder' {
    $s = New-FakeSteam 'guided-none' @()
    $env:MIRAGENET_STEAM_ROOT = $s.Root
    try {
        $g = New-Game
        $r = Guided @('1', (Join-Path $WorkDir 'no-game-here-either'), ('"' + $g + '"'), 'y')
        Check 'says the game was not found' ($r.Output -match 'not found') $r.Output
        Check 'refuses a folder without the exe' ($r.Output -match 'does not hold') $r.Output
        Check 'installs into the folder given (quotes removed)' (Test-Path -LiteralPath (Join-Path $g 'MirageNet.dll')) $r.Output
        $r = Guided @('1', '')
        Check 'Enter quits' (-not $r.Error -and (YesNoAsked $r) -eq 0) ($r.Prompts -join ' | ')
    }
    finally { Remove-Item Env:MIRAGENET_STEAM_ROOT -ErrorAction SilentlyContinue }
}

Case 'guided mode: an unsupported build stops before the question' {
    $s = New-FakeSteam 'guided-bad' @('LibA')
    $exe = Join-Path $s.Games[0] $exeName
    New-FakeExe $exe ($goodStamp + 1) $goodSize
    $before = Snapshot $s.Games[0]
    $env:MIRAGENET_STEAM_ROOT = $s.Root
    try {
        $r = Guided @('1', 'y')
        Check 'one game: no choice asked' (-not ($r.Prompts -match 'Which')) ($r.Prompts -join ' | ')
        Check 'says why' ($r.Output -match 'not the build MirageNet supports') $r.Output
        Check 'no y/N asked' ((YesNoAsked $r) -eq 0) ($r.Prompts -join ' | ')
        Check 'nothing changed' ((Snapshot $s.Games[0]) -eq $before) ''
    }
    finally { Remove-Item Env:MIRAGENET_STEAM_ROOT -ErrorAction SilentlyContinue }
}

Case 'no arguments without an interactive console: no menu and no prompt' {
    Check 'any argument turns the guided mode off' (-not (Use-GuidedMode 1)) ''
    $g = New-Game
    $stdin = Join-Path $WorkDir 'stdin-empty.txt'
    [System.IO.File]::WriteAllText($stdin, '')
    $stdout = Join-Path $WorkDir 'child-out.txt'
    $stderr = Join-Path $WorkDir 'child-err.txt'
    if ($PSVersionTable.PSEdition -eq 'Core') { $shell = Join-Path $PSHOME 'pwsh'; if ($env:OS -eq 'Windows_NT') { $shell += '.exe' } }
    else { $shell = Join-Path $PSHOME 'powershell.exe' }
    # CI's own markers are cleared for the child, so only the redirected console keeps the prompts away.
    $saved = @{}
    foreach ($v in @('CI', 'GITHUB_ACTIONS', 'TF_BUILD', 'MIRAGENET_STEAM_ROOT')) {
        $saved[$v] = [Environment]::GetEnvironmentVariable($v)
        [Environment]::SetEnvironmentVariable($v, $null)
    }
    $env:MIRAGENET_GAME_DIR = $g
    $done = $false
    try {
        $p = Start-Process -FilePath $shell -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $install + '"')) `
            -RedirectStandardInput $stdin -RedirectStandardOutput $stdout -RedirectStandardError $stderr -NoNewWindow -PassThru
        $done = $p.WaitForExit(120000)
        if (-not $done) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    }
    finally {
        Remove-Item Env:MIRAGENET_GAME_DIR -ErrorAction SilentlyContinue
        foreach ($v in $saved.Keys) { [Environment]::SetEnvironmentVariable($v, $saved[$v]) }
    }
    $out = [System.IO.File]::ReadAllText($stdout) + [System.IO.File]::ReadAllText($stderr)
    Check 'finishes without waiting for input' $done $out
    Check 'no menu' ($out -notmatch 'Check only') $out
    Check 'installs as before (MIRAGENET_GAME_DIR)' (Test-Path -LiteralPath (Join-Path $g 'MirageNet.dll')) $out
}

if (-not $SkipBuildCases) {
    Case -Alone 'install from the sources builds first' {
        $g = New-Game
        $r = Run (Join-Path $scripts 'install.ps1') @{ GameDir = $g }
        Check 'install succeeds' (-not $r.Error) $r.Error
        $m = Read-Manifest $g
        Check 'record says sources' ($m.installedFrom -eq 'sources') ''
        Check 'record has the version' ($m.version -match '^\d+\.\d+\.\d+') "('$($m.version)')"
        Check 'record has the build id' ($m.buildId -and $r.Output.Contains("build $($m.buildId)")) "('$($m.buildId)')"
        $null = Run (Join-Path $scripts 'uninstall.ps1') @{ GameDir = $g }
    }

    Case 'a failed build leaves the game folder untouched' {
        $src = Join-Path $WorkDir 'broken-source'
        New-Item -ItemType Directory $src | Out-Null
        # deps\ too, so the copied build finds the pinned package and needs no network.
        foreach ($d in @('scripts', 'src', 'loader', 'deps')) { Copy-Item -LiteralPath (Join-Path $repo $d) (Join-Path $src $d) -Recurse }
        [System.IO.File]::WriteAllText((Join-Path $src 'src/Broken.cs'), "namespace MirageNet { class Broken { int x = } }`r`n")
        $g = New-Game
        $before = Snapshot $g
        $r = Run (Join-Path (Join-Path $src 'scripts') 'install.ps1') @{ GameDir = $g }
        Check 'install fails' ($r.Error -match 'build failed') $r.Error
        Check 'nothing changed' ((Snapshot $g) -eq $before) ''
    }
}

if ($env:OS -eq 'Windows_NT') {
    Case -Alone 'install and uninstall refuse while the game runs' {
        $g = New-Game
        $proc = Join-Path $WorkDir 'proc'
        New-Item -ItemType Directory $proc | Out-Null
        $fake = Join-Path $proc ($script:GameProcessName + '.exe')
        Copy-Item -LiteralPath (Join-Path $env:WINDIR 'System32\PING.EXE') $fake
        $p = Start-Process -FilePath $fake -ArgumentList '-n', '60', '127.0.0.1' -WindowStyle Hidden -PassThru
        try {
            $r = Run $install @{ GameDir = $g }
            Check 'install refused' ($r.Error -match 'running') $r.Error
            $u = Run $uninstall @{ GameDir = $g }
            Check 'uninstall refused' ($u.Error -match 'running') $u.Error
            Check 'nothing changed' (-not (Test-Path -LiteralPath (Join-Path $g 'MirageNet.dll'))) ''
        }
        finally { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue; $p.WaitForExit() }
    }
} else {
    Write-Host '- install and uninstall refuse while the game runs: skipped (Windows only)'
}

if ($Keep) { Write-Host "Work folder kept: $WorkDir" } else { Remove-Item -LiteralPath $WorkDir -Recurse -Force }
Write-Host ''
if ($script:failed -eq 0) { Write-Host "test-install: all checks passed ($($script:passed))" -ForegroundColor Green; exit 0 }
Write-Host "test-install: $($script:failed) check(s) FAILED, $($script:passed) passed" -ForegroundColor Red
exit 1
