# Test for tools\check-repo.ps1, run against small fixture folders (no game files needed):
#   - a clean fixture with dotfiles (.gitattributes, .editorconfig) passes, inside a git work tree and outside one;
#   - a planted e-mail address or Windows profile path makes it fail, also in a dotfile;
#   - outside git, bin\ is skipped and dotfiles are still checked;
#   - in a git work tree, files with non-ASCII names (and, outside Windows, names with a double quote) are checked too,
#     a listed file that can't be opened is reported, and a tracked file deleted from the work tree is skipped.
#   tools\test-check-repo.ps1                  run every case
#   tools\test-check-repo.ps1 -WorkDir <dir>   work in <dir>, which must not exist yet (default: a new temp folder)
#   tools\test-check-repo.ps1 -Keep            keep the work folder for inspection
# The work folder is created by this script and removed at the end (unless -Keep). Exit code 0 = all cases passed.
# Each check runs in a new PowerShell process (the one running this script: Windows PowerShell 5.1 or pwsh), because
# check-repo.ps1 changes the current folder and ends with exit.
param([string]$WorkDir, [switch]$Keep)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$checkRepo = Join-Path (Join-Path $repo 'tools') 'check-repo.ps1'
$shell = (Get-Process -Id $PID).Path

if (-not $WorkDir) { $WorkDir = Join-Path ([System.IO.Path]::GetTempPath()) ('miragenet-test-check-repo-' + [guid]::NewGuid().ToString('N').Substring(0, 8)) }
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
function Write-Text([string]$Path, [string]$Text) {
    New-Item -ItemType Directory -Force (Split-Path -Parent $Path) | Out-Null
    [System.IO.File]::WriteAllText($Path, $Text)
}

# The planted values are built from parts, so this file doesn't trip the check it tests.
$plantedEmail = 'player.one' + '@' + 'mail.example.net'
$plantedProfile = 'C:' + '\Users\' + 'playerone' + '\Documents\notes.txt'

# A fixture folder with dotfiles and ordinary files, all clean. With -Git it is a git work tree (nothing committed:
# check-repo also checks untracked files). Without, it is a plain folder with a bin\ that check-repo must skip.
$fixtureCount = 0
function New-Fixture([switch]$Git) {
    $script:fixtureCount++
    $root = Join-Path $WorkDir ("fixture$($script:fixtureCount)")
    New-Item -ItemType Directory $root | Out-Null
    Write-Text (Join-Path $root '.gitattributes') "* text=auto`n*.sh text eol=lf`n"
    Write-Text (Join-Path $root '.editorconfig') "root = true`n`n[*]`ncharset = utf-8`n"
    Write-Text (Join-Path $root 'README.md') "# Fixture`n`nNothing personal here; contact noreply@miragenet.invalid.`n"
    Write-Text (Join-Path $root 'src/Example.cs') "namespace Fixture`n{`n    public static class Example { }`n}`n"
    if ($Git) {
        Push-Location -LiteralPath $root
        try { & git init -q 2>&1 | Out-Null } finally { Pop-Location }
        if (-not (Test-Path -LiteralPath (Join-Path $root '.git'))) { throw "git init failed in $root" }
    } else {
        # Outside git, bin\ (build output) is skipped; this DLL would otherwise be refused as a binary file type.
        $bin = Join-Path $root 'bin'
        New-Item -ItemType Directory $bin | Out-Null
        [System.IO.File]::WriteAllBytes((Join-Path $bin 'MirageNet.dll'), [byte[]](77, 90, 0, 0))
        # deps\ (the downloaded third-party package) is skipped too.
        $deps = Join-Path $root 'deps'
        New-Item -ItemType Directory $deps | Out-Null
        [System.IO.File]::WriteAllBytes((Join-Path $deps 'example.1.0.0.nupkg'), [byte[]](80, 75, 3, 4, 0, 0))
    }
    return $root
}

# Runs check-repo.ps1 on a fixture in a new process; returns its output and exit code. Git discovery stops at the work
# folder, so a fixture that isn't a git work tree is never taken for part of an outer one.
function Invoke-CheckRepo([string]$Root) {
    $savedCeiling = $env:GIT_CEILING_DIRECTORIES
    $env:GIT_CEILING_DIRECTORIES = $WorkDir
    try {
        $out = & $shell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $checkRepo -Root $Root 2>&1 | Out-String
        $code = $LASTEXITCODE
    } finally {
        $env:GIT_CEILING_DIRECTORIES = $savedCeiling
    }
    return New-Object PSObject -Property @{ Output = $out; Code = $code }
}

function Expect-Pass([string]$Root) {
    $r = Invoke-CheckRepo $Root
    Check 'check-repo passes' ($r.Code -eq 0 -and $r.Output -match 'check-repo: OK') "(exit $($r.Code)): $($r.Output.Trim())"
}
function Expect-Fail([string]$Root, [string]$Problem, [string]$File) {
    $r = Invoke-CheckRepo $Root
    Check "check-repo fails with '$Problem' in $File" ($r.Code -eq 1 -and $r.Output.Contains($File) -and $r.Output.Contains($Problem)) "(exit $($r.Code)): $($r.Output.Trim())"
}

Case 'git work tree: a clean fixture with dotfiles passes' {
    Expect-Pass (New-Fixture -Git)
}

Case 'git work tree: a planted e-mail address fails' {
    $root = New-Fixture -Git
    Write-Text (Join-Path $root 'docs/contact.md') "Questions to $plantedEmail please.`n"
    Expect-Fail $root 'e-mail address' 'docs/contact.md'
}

Case 'git work tree: a planted Windows profile path fails' {
    $root = New-Fixture -Git
    Write-Text (Join-Path $root 'notes.txt') "Saved to $plantedProfile`n"
    Expect-Fail $root 'Windows profile path' 'notes.txt'
}

Case 'git work tree: a planted e-mail address in a dotfile fails' {
    $root = New-Fixture -Git
    Write-Text (Join-Path $root '.contact') "$plantedEmail`n"
    Expect-Fail $root 'e-mail address' '.contact'
}

Case 'git work tree: a third-party DLL or NuGet package outside the ignored folders fails' {
    $root = New-Fixture -Git
    [System.IO.File]::WriteAllBytes((Join-Path $root 'BouncyCastle.Cryptography.dll'), [byte[]](77, 90, 0, 0))
    Expect-Fail $root "file type '.dll'" 'BouncyCastle.Cryptography.dll'
    $root2 = New-Fixture -Git
    Write-Text (Join-Path $root2 'lib/example.1.0.0.nupkg') "not a real package`n"
    Expect-Fail $root2 "file type '.nupkg'" 'lib/example.1.0.0.nupkg'
}

# Non-ASCII names are built from character codes, so this file stays ASCII (Windows PowerShell 5.1 reads a file
# without a BOM in the ANSI code page). git prints such names quoted with octal escapes unless told otherwise. The
# output is matched on the ASCII part of each name: the console code page between the two processes may not carry
# every character.
$uUmlaut = [string][char]0x00DC
$kana = [string][char]0x30BB + [string][char]0x30FC + [string][char]0x30D6

Case 'git work tree: a forbidden file type with a non-ASCII name fails' {
    $root = New-Fixture -Git
    $name = 'research/' + $uUmlaut + 'bersicht.iso'
    Write-Text (Join-Path $root $name) "not a real disc image`n"
    Expect-Fail $root "file type '.iso'" 'research/'
    $root2 = New-Fixture -Git
    $name2 = 'research/' + $kana + '.bin'
    Write-Text (Join-Path $root2 $name2) "not a real save`n"
    Expect-Fail $root2 "file type '.bin'" 'research/'
}

Case 'git work tree: a planted e-mail address in a file with a non-ASCII name fails, and a clean one passes' {
    $root = New-Fixture -Git
    $name = 'docs/' + $kana + '.md'
    Write-Text (Join-Path $root $name) "Questions to $plantedEmail please.`n"
    Expect-Fail $root 'e-mail address' 'docs/'
    $root2 = New-Fixture -Git
    Write-Text (Join-Path $root2 ('docs/' + $uUmlaut + 'bersicht.md')) "# Overview`n"
    $r = Invoke-CheckRepo $root2
    Check 'check-repo passes and counts the file' ($r.Code -eq 0 -and $r.Output -match 'check-repo: OK \(5 files checked') "(exit $($r.Code)): $($r.Output.Trim())"
}

# Windows does not allow '"' in file names; elsewhere git quotes such a name too.
if ([System.IO.Path]::DirectorySeparatorChar -eq '/') {
    Case 'git work tree: a forbidden file type with a double quote in its name fails' {
        $root = New-Fixture -Git
        $name = 'research/save "one".dat'
        Write-Text (Join-Path $root $name) "not a real save`n"
        Expect-Fail $root "file type '.dat'" $name
    }
    # PowerShell reads '\' as a folder separator here, so this name can't be opened: it is reported, not skipped.
    Case 'git work tree: a listed file that can''t be opened is reported' {
        $root = New-Fixture -Git
        [System.IO.File]::WriteAllText($root + '/notes\one.md', "notes`n")
        Expect-Fail $root 'listed by git but not found' 'notes'
    }
}

Case 'git work tree: a tracked file deleted from the work tree is skipped' {
    $root = New-Fixture -Git
    Write-Text (Join-Path $root 'old.md') "old`n"
    Push-Location -LiteralPath $root
    try {
        $ErrorActionPreference = 'Continue'
        & git add -- old.md 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'git add failed' }
    } finally { $ErrorActionPreference = 'Stop'; Pop-Location }
    [System.IO.File]::Delete((Join-Path $root 'old.md'))
    $r = Invoke-CheckRepo $root
    Check 'check-repo passes without the deleted file' ($r.Code -eq 0 -and $r.Output -match 'check-repo: OK \(4 files checked') "(exit $($r.Code)): $($r.Output.Trim())"
}

Case 'outside git: a clean fixture with dotfiles passes, and bin\ and deps\ are skipped' {
    Expect-Pass (New-Fixture)
}

Case 'outside git: a planted e-mail address in a dotfile fails' {
    $root = New-Fixture
    Write-Text (Join-Path $root '.contact') "$plantedEmail`n"
    Expect-Fail $root 'e-mail address' '.contact'
}

Write-Host ''
if (-not $Keep) { Remove-Item -LiteralPath $WorkDir -Recurse -Force -ErrorAction SilentlyContinue }
else { Write-Host "Work folder kept: $WorkDir" }
if ($script:failed -eq 0) {
    Write-Host "test-check-repo: all $($script:passed) checks passed" -ForegroundColor Green
    exit 0
}
Write-Host "test-check-repo: $($script:failed) check(s) failed, $($script:passed) passed" -ForegroundColor Red
exit 1
