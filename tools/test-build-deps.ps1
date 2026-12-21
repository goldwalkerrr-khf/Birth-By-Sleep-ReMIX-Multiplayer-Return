# Test for the dependency step of scripts\build.ps1 (BouncyCastle.Cryptography, pinned by SHA-256), run against
# temporary copies of build.ps1 and src\Core\Dependencies.cs with "build.ps1 -DepsOnly". No network is used: every
# case points MIRAGENET_DEPS_URL at an address that refuses connections, so a download can only fail.
#   tools\test-build-deps.ps1                  run every case (after scripts\build.ps1, which leaves the real
#                                              package in deps\)
#   tools\test-build-deps.ps1 -WorkDir <dir>   work in <dir>, which must not exist yet (default: a new temp folder)
#   tools\test-build-deps.ps1 -Keep            keep the work folder for inspection
# The work folder is created by this script and removed at the end (unless -Keep). Exit code 0 = all cases passed.
param([string]$WorkDir, [switch]$Keep)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$buildScript = Join-Path (Join-Path $repo 'scripts') 'build.ps1'
$depsSource = Join-Path (Join-Path $repo 'src') (Join-Path 'Core' 'Dependencies.cs')
$depsText = [System.IO.File]::ReadAllText($depsSource)
function Get-Pin([string]$Name) {
    $m = [regex]::Match($depsText, 'const\s+string\s+' + $Name + '\s*=\s*"([^"]+)"')
    if (-not $m.Success) { throw "$Name not found in src\Core\Dependencies.cs" }
    return $m.Groups[1].Value
}
$version = Get-Pin 'BouncyCastlePackageVersion'
$dllPin = Get-Pin 'BouncyCastleDllSha256'
$nupkgName = "bouncycastle.cryptography.$version.nupkg"
$realPackage = Join-Path (Join-Path $repo 'deps') $nupkgName
if (-not (Test-Path -LiteralPath $realPackage)) { throw "deps\$nupkgName not found; run scripts\build.ps1 first (it downloads it)." }
$unreachable = 'http://127.0.0.1:9/miragenet-test/' + $nupkgName

if (-not $WorkDir) { $WorkDir = Join-Path ([System.IO.Path]::GetTempPath()) ('miragenet-test-build-deps-' + [guid]::NewGuid().ToString('N').Substring(0, 8)) }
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
function Get-Sha256Bytes([byte[]]$Bytes) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return (-join ($sha.ComputeHash($Bytes) | ForEach-Object { $_.ToString('x2') })) }
    finally { $sha.Dispose() }
}
function Get-Sha256([string]$Path) { return (Get-Sha256Bytes ([System.IO.File]::ReadAllBytes($Path))) }

# A fake repository root: build.ps1, Dependencies.cs (with an optional text replacement) and deps\ holding the given
# package bytes (none when $Package is $null).
$rootCount = 0
function New-Root([byte[]]$Package, [string]$From, [string]$To) {
    $script:rootCount++
    $root = Join-Path $WorkDir ("root$($script:rootCount)")
    New-Item -ItemType Directory -Force (Join-Path $root 'scripts'), (Join-Path $root 'src/Core'), (Join-Path $root 'deps') | Out-Null
    Copy-Item -LiteralPath $buildScript (Join-Path $root 'scripts/build.ps1')
    $text = $depsText
    if ($From) { $text = $text.Replace($From, $To) }
    [System.IO.File]::WriteAllText((Join-Path $root 'src/Core/Dependencies.cs'), $text)
    if ($null -ne $Package) { [System.IO.File]::WriteAllBytes((Join-Path $root "deps/$nupkgName"), $Package) }
    return $root
}

# Runs the copied build.ps1 -DepsOnly in this session with the unreachable URL; returns output and error.
function Invoke-Deps([string]$Root) {
    $r = New-Object PSObject -Property @{ Output = ''; Error = $null }
    $saved = $env:MIRAGENET_DEPS_URL
    $env:MIRAGENET_DEPS_URL = $unreachable
    try { $r.Output = (& (Join-Path $Root 'scripts/build.ps1') -DepsOnly *>&1 | Out-String) }
    catch { $r.Error = $_.Exception.Message }
    finally { $env:MIRAGENET_DEPS_URL = $saved }
    return $r
}
function Test-NoDll([string]$Root) { return -not (Test-Path -LiteralPath (Join-Path $Root 'bin/BouncyCastle.Cryptography.dll')) }

Case 'the pinned package already in deps\ is used offline: no download, the pinned DLL lands in bin\' {
    $root = New-Root ([System.IO.File]::ReadAllBytes($realPackage)) $null $null
    $r = Invoke-Deps $root
    Check 'succeeds' (-not $r.Error) $r.Error
    $dll = Join-Path $root 'bin/BouncyCastle.Cryptography.dll'
    Check 'DLL copied to bin\' (Test-Path -LiteralPath $dll) ''
    if (Test-Path -LiteralPath $dll) { Check 'DLL has the pinned SHA-256' ((Get-Sha256 $dll) -eq $dllPin) '' }
    Check 'no download was tried' ($r.Output -notmatch 'Downloading') $r.Output
}

Case 'a failed download stops the build with a named error and leaves nothing behind' {
    $root = New-Root $null $null $null
    $r = Invoke-Deps $root
    Check 'stops' ([bool]$r.Error) ''
    Check 'named error' ($r.Error -match 'BouncyCastle download failed' -and $r.Error -match [regex]::Escape($unreachable)) $r.Error
    Check 'says how to build offline' ($r.Error -match [regex]::Escape("deps")) $r.Error
    Check 'no package or partial file left' (@(Get-ChildItem -LiteralPath (Join-Path $root 'deps')).Count -eq 0) ''
    Check 'no DLL in bin\' (Test-NoDll $root) ''
}

Case 'a package with the wrong SHA-256 stops the build with a named error and is not replaced' {
    $bad = [System.Text.Encoding]::ASCII.GetBytes('not the package')
    $root = New-Root $bad $null $null
    $r = Invoke-Deps $root
    Check 'stops' ([bool]$r.Error) ''
    Check 'named error' ($r.Error -match 'BouncyCastle package hash mismatch' -and $r.Error -match [regex]::Escape($nupkgName)) $r.Error
    Check 'no download was tried' ($r.Error -notmatch 'download failed') $r.Error
    Check 'the planted file is untouched' ((Get-Sha256 (Join-Path $root "deps/$nupkgName")) -eq (Get-Sha256Bytes $bad)) ''
    Check 'no DLL in bin\' (Test-NoDll $root) ''
}

Case 'a DLL whose SHA-256 differs from the pin stops the build with a named error' {
    $root = New-Root ([System.IO.File]::ReadAllBytes($realPackage)) $dllPin ('0' * 64)
    $r = Invoke-Deps $root
    Check 'stops' ([bool]$r.Error) ''
    Check 'named error' ($r.Error -match 'BouncyCastle DLL hash mismatch' -and $r.Error -match 'BouncyCastle.Cryptography.dll') $r.Error
    Check 'no DLL in bin\' (Test-NoDll $root) ''
}

Case 'a pin that is not a SHA-256 stops the build' {
    $root = New-Root ([System.IO.File]::ReadAllBytes($realPackage)) $dllPin 'not-a-hash'
    $r = Invoke-Deps $root
    Check 'stops' ([bool]$r.Error -and $r.Error -match 'BouncyCastleDllSha256') $r.Error
}

Case 'deps\, bin\ and package files stay out of git' {
    $ignore = [System.IO.File]::ReadAllText((Join-Path $repo '.gitignore'))
    Check '.gitignore has deps/' ($ignore -match '(?m)^deps/\s*$') ''
    Check '.gitignore has bin/' ($ignore -match '(?m)^bin/\s*$') ''
    Check '.gitignore has *.nupkg' ($ignore -match '(?m)^\*\.nupkg\s*$') ''
    Check '.gitignore has *.dll' ($ignore -match '(?m)^\*\.dll\s*$') ''
}

Write-Host ''
if (-not $Keep) { Remove-Item -LiteralPath $WorkDir -Recurse -Force -ErrorAction SilentlyContinue }
else { Write-Host "Work folder kept: $WorkDir" }
if ($script:failed -eq 0) { Write-Host "test-build-deps: all $($script:passed) checks passed" -ForegroundColor Green; exit 0 }
Write-Host "test-build-deps: $($script:failed) check(s) failed, $($script:passed) passed" -ForegroundColor Red
exit 1
