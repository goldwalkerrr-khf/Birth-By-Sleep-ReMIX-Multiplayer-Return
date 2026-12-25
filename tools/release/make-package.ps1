# Makes the release ZIP from an already built bin\ (CI runs scripts\build.ps1 -Test first): bin\MirageNet.dll and
# bin\BouncyCastle.Cryptography.dll, which must have the SHA-256 pinned in scripts\common.ps1.
#   tools\release\make-package.ps1 -Tag v0.1.0 -OutDir <new or empty folder outside the repository>
# Writes <OutDir>\MirageNet-<tag>.zip with:
#   MirageNet.dll, BouncyCastle.Cryptography.dll and                       the three files that go next to the
#   KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config                     game exe
#   THIRD-PARTY-NOTICES.txt                                                BouncyCastle's MIT licence notice
#   LICENSE.txt, NOTICE.txt                                                MirageNet's MIT licence (LICENSE) and the
#                                                                          notices of the code it adapts (NOTICE.md)
#   INSTALL.txt, VERSION.txt, SHA256SUMS.txt                               manual install notes, tag, file hashes
#   install.cmd, uninstall.cmd, scripts\                                   the installer, which uses the files
#                                                                          as they are when there are no sources
#   scripts/install.sh, uninstall.sh, common.sh                            the experimental Linux and Steam Deck
#                                                                          installer (LF line endings; ZIP keeps no
#                                                                          executable bit, so INSTALL.txt says bash)
# and <OutDir>\release-notes.md for the draft release.
param([Parameter(Mandatory = $true)][string]$Tag, [Parameter(Mandatory = $true)][string]$OutDir)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
. (Join-Path (Join-Path $repo 'scripts') 'common.ps1')
$configName = "$($script:GameExeName).config"
if ($Tag -notmatch '^v[0-9A-Za-z][0-9A-Za-z.+-]*$') { throw "Unexpected tag '$Tag' (expected v<version>, for example v0.1.0)." }

$dll = Join-Path (Join-Path $repo 'bin') 'MirageNet.dll'
if (-not (Test-Path -LiteralPath $dll)) { throw 'bin\MirageNet.dll not found; run scripts\build.ps1 first.' }
$bcFile = $script:BouncyCastleFile
$bc = Join-Path (Join-Path $repo 'bin') $bcFile
if (-not (Test-Path -LiteralPath $bc)) { throw "bin\$bcFile not found; run scripts\build.ps1 first (it fetches and checks it)." }
$bcHave = (Get-FileHash -LiteralPath $bc -Algorithm SHA256).Hash.ToLowerInvariant()
if ($bcHave -ne $script:BouncyCastleSha256) {
    throw "bin\$bcFile is not the pinned file (SHA-256 $bcHave, expected $($script:BouncyCastleSha256)); run scripts\build.ps1 again."
}
$name = "MirageNet-$Tag"
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path -LiteralPath $OutDir).Path
$zip = Join-Path $OutDir "$name.zip"
if (Test-Path -LiteralPath $zip) { throw "$zip already exists." }

# Package path -> source file. INSTALL.txt and the licence texts are written with Windows line endings for Notepad.
$files = [ordered]@{
    'MirageNet.dll' = $dll
    $bcFile = $bc
    $configName = (Join-Path (Join-Path $repo 'loader') $configName)
    'install.cmd' = (Join-Path $repo 'install.cmd')
    'uninstall.cmd' = (Join-Path $repo 'uninstall.cmd')
    'scripts/common.ps1' = (Join-Path (Join-Path $repo 'scripts') 'common.ps1')
    'scripts/install.ps1' = (Join-Path (Join-Path $repo 'scripts') 'install.ps1')
    'scripts/uninstall.ps1' = (Join-Path (Join-Path $repo 'scripts') 'uninstall.ps1')
}
$texts = [ordered]@{
    'INSTALL.txt' = ([System.IO.File]::ReadAllText((Join-Path $PSScriptRoot 'INSTALL.txt')).Replace("`r", '').Replace("`n", "`r`n"))
    'VERSION.txt' = "$($Tag.Substring(1))`r`n"
    'THIRD-PARTY-NOTICES.txt' = ([System.IO.File]::ReadAllText((Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.txt')).Replace("`r", '').Replace("`n", "`r`n").Replace('@BOUNCYCASTLE_SHA256@', $script:BouncyCastleSha256))
    'LICENSE.txt' = ([System.IO.File]::ReadAllText((Join-Path $repo 'LICENSE')).Replace("`r", '').Replace("`n", "`r`n"))
    'NOTICE.txt' = ([System.IO.File]::ReadAllText((Join-Path $repo 'NOTICE.md')).Replace("`r", '').Replace("`n", "`r`n"))
}
# The Linux scripts keep LF line endings, whatever the checkout did (bash fails on a CR at the end of a line).
foreach ($sh in @('common.sh', 'install.sh', 'uninstall.sh')) {
    $texts["scripts/$sh"] = [System.IO.File]::ReadAllText((Join-Path (Join-Path $repo 'scripts') $sh)).Replace("`r", '')
}

$sha = [System.Security.Cryptography.SHA256]::Create()
function Hex([byte[]]$Bytes) { return (-join ($sha.ComputeHash($Bytes) | ForEach-Object { $_.ToString('x2') })) }
$contents = [ordered]@{}
foreach ($k in $files.Keys) { $contents[$k] = [System.IO.File]::ReadAllBytes($files[$k]) }
# UTF-8 without a BOM: the same bytes as ASCII for ASCII text, and any other character in the notices is kept.
$utf8 = New-Object System.Text.UTF8Encoding($false)
foreach ($k in $texts.Keys) { $contents[$k] = $utf8.GetBytes($texts[$k]) }
# Stable ZIP: entries in ordinal order, all dated SOURCE_DATE_EPOCH if set, else the checked-out commit's time (the
# tag commit in CI), else 1980-01-01. The same files then give the same ZIP (docs/RELEASING.md, "Reproducibility").
$epoch = $env:SOURCE_DATE_EPOCH
if (-not $epoch) {
    try { $ErrorActionPreference = 'Continue'; $epoch = (& git -C $repo log -1 --format=%ct 2>$null | Out-String).Trim(); if ($LASTEXITCODE -ne 0) { $epoch = '' } }
    catch { $epoch = '' }
    finally { $ErrorActionPreference = 'Stop' }
}
if (-not $epoch) { $epoch = '315532800' }
if ($epoch -notmatch '^[0-9]+$') { throw "SOURCE_DATE_EPOCH '$epoch' is not a number of seconds." }
$stamp = [DateTimeOffset]::FromUnixTimeSeconds([long]$epoch)

$sums = New-Object System.Text.StringBuilder
$names = [string[]]@($contents.Keys)
[Array]::Sort($names, [StringComparer]::Ordinal)
# LF, or "sha256sum -c" on Linux looks for names that end in a carriage return.
foreach ($k in $names) { [void]$sums.Append((Hex $contents[$k])).Append('  ').Append($k).Append("`n") }
$contents['SHA256SUMS.txt'] = [System.Text.Encoding]::ASCII.GetBytes($sums.ToString())
$names = [string[]]@($contents.Keys)
[Array]::Sort($names, [StringComparer]::Ordinal)

# Entries are written one by one with '/' separators (some ZIP helpers of older .NET versions write '\').
Add-Type -AssemblyName System.IO.Compression
$stream = [System.IO.File]::Open($zip, 'CreateNew')
try {
    $archive = New-Object System.IO.Compression.ZipArchive($stream, [System.IO.Compression.ZipArchiveMode]::Create)
    foreach ($k in $names) {
        $entry = $archive.CreateEntry($k, [System.IO.Compression.CompressionLevel]::Optimal)
        $entry.LastWriteTime = $stamp
        $w = $entry.Open()
        $w.Write($contents[$k], 0, $contents[$k].Length)
        $w.Dispose()
    }
    $archive.Dispose()
}
finally { $stream.Dispose() }

$buildId = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($dll).ProductVersion
$zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
$notes = @(
    "MirageNet $Tag (build id $buildId).",
    '',
    "Download $name.zip and follow INSTALL.txt inside it, or see docs/INSTALL.md. It works only with the Steam release of",
    'KINGDOM HEARTS HD 1.5+2.5 ReMIX of July 2024 (Steam buildid 15194255).',
    '',
    "SHA-256 of $name.zip: $zipHash"
) -join "`n"
[System.IO.File]::WriteAllText((Join-Path $OutDir 'release-notes.md'), $notes + "`n")

Write-Host "Packaged $zip ($($contents.Count) files, build id $buildId)"
Write-Host "SHA-256 $zipHash"
