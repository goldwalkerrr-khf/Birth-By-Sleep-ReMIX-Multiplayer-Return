# Test for the release tools, run against temporary copies (no build and no game files needed):
#   - tools\release\check-version.ps1: Mod.Version needs a CHANGELOG.md section, a tag must be "v" + Mod.Version,
#     and -NotesOut writes that section;
#   - tools\release\make-package.ps1: the ZIP is stable (sorted entries, fixed timestamps), packed from dummy DLLs; it
#     carries BouncyCastle.Cryptography.dll only when that file has the pinned SHA-256, plus its licence notice, and
#     MirageNet's LICENSE and NOTICE.md as LICENSE.txt and NOTICE.txt.
#   tools\test-release.ps1                  run every case
#   tools\test-release.ps1 -WorkDir <dir>   work in <dir>, which must not exist yet (default: a new temp folder)
#   tools\test-release.ps1 -Keep            keep the work folder for inspection
# The work folder is created by this script and removed at the end (unless -Keep). Exit code 0 = all cases passed.
param([string]$WorkDir, [switch]$Keep)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$checkVersion = Join-Path (Join-Path $repo 'tools') (Join-Path 'release' 'check-version.ps1')

if (-not $WorkDir) { $WorkDir = Join-Path ([System.IO.Path]::GetTempPath()) ('miragenet-test-release-' + [guid]::NewGuid().ToString('N').Substring(0, 8)) }
if (Test-Path -LiteralPath $WorkDir) { throw "The work folder $WorkDir already exists; pass a new one." }
New-Item -ItemType Directory $WorkDir | Out-Null
$WorkDir = (Resolve-Path -LiteralPath $WorkDir).Path

$script:failed = 0
$script:passed = 0
function Check([string]$What, [bool]$Ok, [string]$Detail) {
    if ($Ok) { $script:passed++ } else { $script:failed++; Write-Host "    FAIL: $What $Detail" -ForegroundColor Red }
}
function Case([string]$Name, [scriptblock]$Body) {
    $before = $script:failed
    Write-Host "- $Name"
    try { & $Body } catch { $script:failed++; Write-Host "    FAIL: unexpected error: $($_.Exception.Message)" -ForegroundColor Red }
    if ($script:failed -eq $before) { Write-Host '    ok' }
}

# Runs a script in this session; returns its output (all streams), exit code and the error it stopped with, if any.
function Run([string]$Script, [hashtable]$Params) {
    $r = New-Object PSObject -Property @{ Output = ''; Code = 0; Error = $null }
    $global:LASTEXITCODE = 0
    try { $r.Output = (& $Script @Params *>&1 | Out-String); $r.Code = $LASTEXITCODE }
    catch { $r.Error = $_.Exception.Message; $r.Code = -1 }
    return $r
}
function Write-Text([string]$Path, [string]$Text) {
    New-Item -ItemType Directory -Force (Split-Path -Parent $Path) | Out-Null
    [System.IO.File]::WriteAllText($Path, $Text)
}

# A fake repository root holding the version check, a copy of src\Mod.cs with the given version, and the given
# CHANGELOG.md (none when $Changelog is $null).
$rootCount = 0
function New-Root([string]$Version, [string]$Changelog) {
    $script:rootCount++
    $root = Join-Path $WorkDir ("root$($script:rootCount)")
    New-Item -ItemType Directory -Force (Join-Path $root 'tools/release') | Out-Null
    if (Test-Path -LiteralPath $checkVersion) { Copy-Item -LiteralPath $checkVersion (Join-Path $root 'tools/release/check-version.ps1') }
    $mod = [System.IO.File]::ReadAllText((Join-Path $repo 'src/Mod.cs'))
    $mod = [regex]::Replace($mod, '(public\s+const\s+string\s+Version\s*=\s*")[^"]*(")', '${1}' + $Version + '${2}')
    Write-Text (Join-Path $root 'src/Mod.cs') $mod
    if ($null -ne $Changelog) { Write-Text (Join-Path $root 'CHANGELOG.md') $Changelog.Replace("`r", '') }
    return $root
}
function Check-Version([string]$Root, [hashtable]$Params) { return (Run (Join-Path $Root 'tools/release/check-version.ps1') $Params) }

$changelog = @'
# Changelog

## [Unreleased]

### Added
- unreleased-line

## [1.2.30] - 2030-03-03

- near-miss-line

## [1.2.3] - 2030-02-02

### Fixed
- section-line-1
- section-line-2

## [1.2.2] - 2030-01-01

- older-line

[Unreleased]: https://example.com/compare/v1.2.3...HEAD
[1.2.3]: https://example.com/releases/tag/v1.2.3
'@

Case 'the repository itself: Mod.Version has a CHANGELOG.md section' {
    $r = Run $checkVersion @{}
    Check 'check-version passes' ($r.Code -eq 0) "(exit $($r.Code)) $($r.Error) $($r.Output)"
}

Case 'happy path: matching tag, and -NotesOut writes only that section' {
    $root = New-Root '1.2.3' $changelog
    $notes = Join-Path $WorkDir 'notes1/changelog.md'
    $r = Check-Version $root @{ Tag = 'v1.2.3'; NotesOut = $notes }
    Check 'passes' ($r.Code -eq 0) "(exit $($r.Code)) $($r.Error) $($r.Output)"
    Check 'notes written' (Test-Path -LiteralPath $notes) ''
    if (Test-Path -LiteralPath $notes) {
        $text = [System.IO.File]::ReadAllText($notes)
        Check 'notes hold the section' ($text.Contains('### Fixed') -and $text.Contains('- section-line-1') -and $text.Contains('- section-line-2')) $text
        Check 'notes hold nothing else' (-not ($text -match 'unreleased-line|near-miss-line|older-line|example\.com|## \[')) $text
        Check 'notes start and end without blank lines' ($text.StartsWith('### Fixed') -and $text.EndsWith("section-line-2`n")) $text
    }
    $r = Check-Version $root @{}
    Check 'passes without a tag' ($r.Code -eq 0) "(exit $($r.Code)) $($r.Error) $($r.Output)"
}

Case 'mismatched tag is refused' {
    $root = New-Root '1.2.3' $changelog
    $notes = Join-Path $WorkDir 'notes2/changelog.md'
    foreach ($tag in @('v1.2.4', '1.2.3', 'v1.2.3-rc1', '')) {
        $r = Check-Version $root @{ Tag = $tag; NotesOut = $notes }
        Check "tag '$tag' refused" ($r.Code -ne 0 -and -not $r.Error) "(exit $($r.Code)) $($r.Error)"
    }
    Check 'no notes written' (-not (Test-Path -LiteralPath $notes)) ''
}

Case 'missing CHANGELOG.md section is refused (a version bump without an entry)' {
    foreach ($v in @('1.3.0', '1.2.31')) {
        $root = New-Root $v $changelog
        $r = Check-Version $root @{}
        Check "Mod.Version $v refused" ($r.Code -ne 0 -and -not $r.Error) "(exit $($r.Code)) $($r.Error)"
        $r = Check-Version $root @{ Tag = "v$v" }
        Check "Mod.Version $v with its tag refused" ($r.Code -ne 0 -and -not $r.Error) "(exit $($r.Code)) $($r.Error)"
    }
    $root = New-Root '1.2.3' ($changelog.Replace('## [1.2.3] - 2030-02-02', '### [1.2.3]'))
    $r = Check-Version $root @{}
    Check 'a sub-heading is not a section' ($r.Code -ne 0 -and -not $r.Error) "(exit $($r.Code)) $($r.Error)"
    $root = New-Root '1.2.3' "# Changelog`n`n## [1.2.3]`n`n## [1.2.2]`n- older-line`n"
    $r = Check-Version $root @{}
    Check 'an empty section is refused' ($r.Code -ne 0 -and -not $r.Error) "(exit $($r.Code)) $($r.Error)"
    $root = New-Root '1.2.3' $null
    $r = Check-Version $root @{}
    Check 'no CHANGELOG.md is refused' ($r.Code -ne 0 -and -not $r.Error) "(exit $($r.Code)) $($r.Error)"
}

Case 'control: the same fake root passes once the section is added' {
    # Guards the refusals above against passing for the wrong reason (for example a broken fake root).
    $root = New-Root '1.3.0' ($changelog.Replace('## [Unreleased]', "## [Unreleased]`n`n## [1.3.0] - 2030-04-04`n`n- new-line"))
    $r = Check-Version $root @{ Tag = 'v1.3.0' }
    Check 'passes' ($r.Code -eq 0) "(exit $($r.Code)) $($r.Error) $($r.Output)"
}

# A fake repository for make-package: the repository's root files, scripts\, loader\ and tools\release\, plus a
# dummy bin\MirageNet.dll and a dummy bin\BouncyCastle.Cryptography.dll (any bytes do; the ZIP only carries them).
# The real BouncyCastle pin in the copied scripts\common.ps1 is replaced by the dummy's SHA-256, unless -KeepPin.
$bcName = 'BouncyCastle.Cryptography.dll'
$realPin = [regex]::Match([System.IO.File]::ReadAllText((Join-Path $repo 'src/Core/Dependencies.cs')), 'BouncyCastleDllSha256\s*=\s*"([0-9a-f]{64})"').Groups[1].Value
function New-PackageRoot([string]$Name, [switch]$KeepPin) {
    $root = Join-Path $WorkDir $Name
    New-Item -ItemType Directory -Force (Join-Path $root 'tools') | Out-Null
    Get-ChildItem -LiteralPath $repo -File | ForEach-Object { Copy-Item -LiteralPath $_.FullName (Join-Path $root $_.Name) }
    foreach ($d in @('scripts', 'loader')) { Copy-Item -LiteralPath (Join-Path $repo $d) (Join-Path $root $d) -Recurse }
    Copy-Item -LiteralPath (Join-Path $repo 'tools/release') (Join-Path $root 'tools/release') -Recurse
    Write-Text (Join-Path $root 'bin/MirageNet.dll') 'not a real DLL'
    Write-Text (Join-Path $root "bin/$bcName") 'not the real BouncyCastle DLL'
    if (-not $KeepPin) {
        $common = Join-Path $root 'scripts/common.ps1'
        $dummy = (Get-FileHash -LiteralPath (Join-Path $root "bin/$bcName") -Algorithm SHA256).Hash.ToLowerInvariant()
        [System.IO.File]::WriteAllText($common, [System.IO.File]::ReadAllText($common).Replace($realPin, $dummy))
    }
    return $root
}
function Pack([string]$Root, [string]$Out) {
    $null = & (Join-Path $Root 'tools/release/make-package.ps1') -Tag 'v0.0.0-test' -OutDir $Out *>&1
    return (Join-Path $Out 'MirageNet-v0.0.0-test.zip')
}
function Zip-Text([string]$Zip, [string]$Entry) {
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $z = [System.IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        $e = $z.GetEntry($Entry)
        if (-not $e) { return $null }
        $r = New-Object System.IO.StreamReader($e.Open())
        try { return $r.ReadToEnd() } finally { $r.Dispose() }
    }
    finally { $z.Dispose() }
}
function Zip-Entries([string]$Zip) {
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $z = [System.IO.Compression.ZipFile]::OpenRead($Zip)
    try { return @($z.Entries | ForEach-Object { New-Object PSObject -Property @{ Name = $_.FullName; Time = $_.LastWriteTime.DateTime } }) }
    finally { $z.Dispose() }
}
function Sha256([string]$Path) { return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
function Check-Stable([string]$Zip, [datetime]$Expected) {
    $entries = Zip-Entries $Zip
    $names = [string[]]($entries | ForEach-Object { $_.Name })
    $sorted = [string[]]($entries | ForEach-Object { $_.Name })
    [Array]::Sort($sorted, [StringComparer]::Ordinal)
    Check 'entries in ordinal order' (($names -join '|') -ceq ($sorted -join '|')) ($names -join ', ')
    $wrong = @($entries | Where-Object { $_.Time -ne $Expected })
    Check "every entry dated $($Expected.ToString('s'))" ($wrong.Count -eq 0) (($wrong | ForEach-Object { "$($_.Name) $($_.Time.ToString('s'))" }) -join ', ')
}

# Runs git in a fake root; git's progress and hints on stderr are not errors.
function Invoke-Git([string]$Dir, [string[]]$GitArgs) {
    $ErrorActionPreference = 'Continue'
    $o = (& git -C $Dir @GitArgs 2>&1 | Out-String)
    if ($LASTEXITCODE -ne 0) { throw "git $($GitArgs -join ' ') failed: $o" }
}

Case 'the release ZIP carries BouncyCastle, its licence notice, and both in SHA256SUMS.txt' {
    Check 'pin found in Dependencies.cs' ($realPin.Length -eq 64) ''
    $root = New-PackageRoot 'pkg-bc'
    $zip = Pack $root (Join-Path $WorkDir 'dist-bc')
    $names = @(Zip-Entries $zip | ForEach-Object { $_.Name })
    Check 'BouncyCastle DLL in the ZIP' ($names -contains $bcName) ($names -join ', ')
    Check 'THIRD-PARTY-NOTICES.txt in the ZIP' ($names -contains 'THIRD-PARTY-NOTICES.txt') ($names -join ', ')
    $sums = Zip-Text $zip 'SHA256SUMS.txt'
    Check 'SHA256SUMS.txt has LF line endings, for sha256sum -c' (-not $sums.Contains("`r")) ''
    Check 'SHA256SUMS.txt lists the DLL' ($sums -match ('(?m)^[0-9a-f]{64}  ' + [regex]::Escape($bcName) + '\r?$')) $sums
    Check 'SHA256SUMS.txt lists the notice' ($sums -match '(?m)^[0-9a-f]{64}  THIRD-PARTY-NOTICES\.txt\r?$') $sums
    $notice = Zip-Text $zip 'THIRD-PARTY-NOTICES.txt'
    Check 'the notice holds BouncyCastle''s MIT licence' ($notice -match 'Legion of the Bouncy Castle' -and $notice -match 'MIT License' -and $notice -match 'WITHOUT WARRANTY') $notice
    Check 'the notice has Windows line endings' ($notice -and $notice.Contains("`r`n") -and -not ($notice -match '[^\r]\n')) ''
    $install = Zip-Text $zip 'INSTALL.txt'
    Check 'INSTALL.txt names the three files for a manual install' ($install -match 'copy the three files' -and $install.Contains($bcName)) ''
}

Case 'the release ZIP carries MirageNet''s licence and the notices of the adapted code' {
    $root = New-PackageRoot 'pkg-notices'
    $zip = Pack $root (Join-Path $WorkDir 'dist-notices')
    $names = @(Zip-Entries $zip | ForEach-Object { $_.Name })
    $sums = Zip-Text $zip 'SHA256SUMS.txt'
    foreach ($n in @('LICENSE.txt', 'NOTICE.txt')) {
        Check "$n in the ZIP" ($names -contains $n) ($names -join ', ')
        Check "SHA256SUMS.txt lists $n" ($sums -match ('(?m)^[0-9a-f]{64}  ' + [regex]::Escape($n) + '\r?$')) $sums
    }
    $license = Zip-Text $zip 'LICENSE.txt'
    $source = [System.IO.File]::ReadAllText((Join-Path $repo 'LICENSE')).Replace("`r", '').Replace("`n", "`r`n")
    Check 'LICENSE.txt is the repository''s LICENSE with Windows line endings' ($license -ceq $source) ''
    Check 'LICENSE.txt holds MirageNet''s MIT licence' ($license -match 'MirageNet contributors' -and $license -match 'MIT License') ''
    $notice = Zip-Text $zip 'NOTICE.txt'
    $source = [System.IO.File]::ReadAllText((Join-Path $repo 'NOTICE.md')).Replace("`r", '').Replace("`n", "`r`n")
    Check 'NOTICE.txt is the repository''s NOTICE.md with Windows line endings' ($notice -ceq $source) ''
    Check 'NOTICE.txt holds the Insaniquarium - Remastered Mod notice' ($notice -match 'Insaniquarium - Remastered Mod contributors' -and $notice -match 'WITHOUT WARRANTY') ''
    $third = Zip-Text $zip 'THIRD-PARTY-NOTICES.txt'
    Check 'THIRD-PARTY-NOTICES.txt points to the two files in the ZIP' ($third.Contains('LICENSE.txt') -and $third.Contains('NOTICE.txt') -and -not $third.Contains('source repository')) ''
    $install = Zip-Text $zip 'INSTALL.txt'
    Check 'INSTALL.txt lists the two files' ($install.Contains('LICENSE.txt') -and $install.Contains('NOTICE.txt')) ''
}

Case 'make-package refuses a BouncyCastle DLL that is not the pinned one, or none' {
    $root = New-PackageRoot 'pkg-badbc' -KeepPin
    $out = Join-Path $WorkDir 'dist-badbc'
    $r = Run (Join-Path $root 'tools/release/make-package.ps1') @{ Tag = 'v0.0.0-test'; OutDir = $out }
    Check 'refused' ($r.Error -match [regex]::Escape($bcName) -and $r.Error -match 'SHA-256') "$($r.Error)"
    Check 'no ZIP written' (-not (Test-Path -LiteralPath (Join-Path $out 'MirageNet-v0.0.0-test.zip'))) ''
    $root2 = New-PackageRoot 'pkg-nobc'
    [System.IO.File]::Move((Join-Path $root2 "bin/$bcName"), (Join-Path $root2 "bin/$bcName.moved"))
    $out2 = Join-Path $WorkDir 'dist-nobc'
    $r2 = Run (Join-Path $root2 'tools/release/make-package.ps1') @{ Tag = 'v0.0.0-test'; OutDir = $out2 }
    Check 'refused without the DLL' ($r2.Error -match [regex]::Escape($bcName)) "$($r2.Error)"
    Check 'no ZIP written without the DLL' (-not (Test-Path -LiteralPath (Join-Path $out2 'MirageNet-v0.0.0-test.zip'))) ''
}

$savedEpoch = $env:SOURCE_DATE_EPOCH
Case 'the release ZIP is stable: same files give the same bytes (SOURCE_DATE_EPOCH)' {
    $root = New-PackageRoot 'pkg1'
    $env:SOURCE_DATE_EPOCH = '1700000000'
    $zip1 = Pack $root (Join-Path $WorkDir 'dist1')
    Start-Sleep -Milliseconds 2500   # a clock-based timestamp would differ by now (ZIP times have 2 s steps)
    $zip2 = Pack $root (Join-Path $WorkDir 'dist2')
    Check 'same SHA-256 for two packs' ((Sha256 $zip1) -eq (Sha256 $zip2)) ''
    Check-Stable $zip1 ([DateTimeOffset]::FromUnixTimeSeconds(1700000000).UtcDateTime)
    $notes = [System.IO.File]::ReadAllText((Join-Path $WorkDir 'dist1/release-notes.md'))
    Check 'release notes give the ZIP hash' ($notes.ToLowerInvariant().Contains((Sha256 $zip1).ToLowerInvariant())) ''
}
$env:SOURCE_DATE_EPOCH = $savedEpoch

Case 'the release ZIP takes its time from the checked-out commit (the tag commit in CI)' {
    $root = New-PackageRoot 'pkg2'
    $saved = @($env:SOURCE_DATE_EPOCH, $env:GIT_AUTHOR_DATE, $env:GIT_COMMITTER_DATE)
    try {
        $env:SOURCE_DATE_EPOCH = $null
        $env:GIT_AUTHOR_DATE = '2001-02-03T04:05:06Z'
        $env:GIT_COMMITTER_DATE = '2001-02-03T04:05:06Z'
        Invoke-Git $root @('init', '-q')
        Invoke-Git $root @('add', '-A')
        Invoke-Git $root @('-c', 'user.name=test', '-c', 'user.email=test@example.com', '-c', 'commit.gpgsign=false', 'commit', '-q', '--no-verify', '-m', 'test')
    }
    finally { $env:SOURCE_DATE_EPOCH = $saved[0]; $env:GIT_AUTHOR_DATE = $saved[1]; $env:GIT_COMMITTER_DATE = $saved[2] }
    $env:SOURCE_DATE_EPOCH = $null
    try { $zip = Pack $root (Join-Path $WorkDir 'dist3') } finally { $env:SOURCE_DATE_EPOCH = $savedEpoch }
    Check-Stable $zip (New-Object DateTime 2001, 2, 3, 4, 5, 6)
}

Write-Host ''
if (-not $Keep) { Remove-Item -LiteralPath $WorkDir -Recurse -Force -ErrorAction SilentlyContinue }
else { Write-Host "Work folder kept: $WorkDir" }
if ($script:failed -eq 0) { Write-Host "test-release: all $($script:passed) checks passed" -ForegroundColor Green; exit 0 }
Write-Host "test-release: $($script:failed) check(s) failed, $($script:passed) passed" -ForegroundColor Red
exit 1
