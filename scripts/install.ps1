# Installs MirageNet into the KINGDOM HEARTS HD 1.5+2.5 ReMIX folder (Birth by Sleep only).
# Adds three files next to the game exe, plus a MirageNet folder for settings, logs and the install record:
#   MirageNet.dll
#   BouncyCastle.Cryptography.dll   (the encryption library, MIT; checked against its pinned SHA-256)
#   KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config
#   MirageNet\install.json   (what was installed, with SHA-256 hashes, and any config backup)
# A config that belongs to something else is backed up first; uninstall.cmd removes MirageNet and restores it.
#   install.cmd                       double-clicked (no arguments, in a console window): the guided mode, a menu
#                                     (install, uninstall, check only), the game found through Steam, the plan; Enter twice installs
#   install.cmd <any option>          no questions: build from the sources, then install (finds the game through Steam)
#   install.cmd -GameDir "<folder>"   install into that game folder
#   install.cmd -WhatIf               list every change without making any
#   install.cmd -Force                install even if the exe isn't the supported Steam build (the mod stays passive)
# From a release ZIP (the three files next to install.cmd, no src\ folder) nothing is built: the files from the ZIP
# are installed as they are.
param([string]$GameDir, [switch]$Force, [switch]$WhatIf)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot   # the repository (or release package) root; this script lives in scripts\
. (Join-Path $PSScriptRoot 'common.ps1')
# No arguments in a console where someone can answer: the guided mode, which runs this script again with -GameDir.
# Any argument, CI or redirected input or output: no questions, exactly as before.
if (Use-GuidedMode ($PSBoundParameters.Count + $args.Count)) { Invoke-Guided -ScriptsDir $PSScriptRoot -RepoRoot $root -Default '1'; return }
$exeName = $script:GameExeName
$configName = "$exeName.config"

# Where the files come from: the sources (built first) or a release package.
$version = $null
if (Test-Path -LiteralPath (Join-Path $root 'src')) {
    $fromSources = $true
    $dll = Join-Path (Join-Path $root 'bin') 'MirageNet.dll'
    $bcSource = Join-Path (Join-Path $root 'bin') $script:BouncyCastleFile
    $configSource = Join-Path (Join-Path $root 'loader') $configName
    $m = Select-String -LiteralPath (Join-Path (Join-Path $root 'src') 'Mod.cs') -Pattern 'const string Version = "([^"]+)"'
    if ($m) { $version = $m.Matches[0].Groups[1].Value }
} elseif ((Test-Path -LiteralPath (Join-Path $root 'MirageNet.dll')) -and (Test-Path -LiteralPath (Join-Path $root $configName))) {
    $fromSources = $false
    $dll = Join-Path $root 'MirageNet.dll'
    $bcSource = Join-Path $root $script:BouncyCastleFile
    $configSource = Join-Path $root $configName
    $versionFile = Join-Path $root 'VERSION.txt'
    if (Test-Path -LiteralPath $versionFile) { $version = (Get-Content -LiteralPath $versionFile -TotalCount 1).Trim() }
} else {
    throw "Found neither the MirageNet sources (src\) nor a release package (MirageNet.dll and $configName) in $root."
}

# The game folder and its exe.
$GameDir = Find-GameDir -Explicit $GameDir -RepoRoot $root
$exeBuild = Get-ExeBuild (Join-Path $GameDir $exeName)
if (-not $exeBuild -or -not $exeBuild.Supported) {
    $found = 'not a readable Windows executable'
    if ($exeBuild) { $found = $exeBuild.Text }
    $msg = "This Birth by Sleep exe ($found) is not the build MirageNet supports: $($script:SupportedBuildText). " +
        'Other releases, such as the Epic Games Store version, are not supported.'
    if (-not $Force) { throw ($msg + ' Nothing was changed. Run with -Force to install anyway (MirageNet then stays passive in the game).') }
    Write-Warning ($msg + ' Installing anyway (-Force); MirageNet will stay passive in the game.')
}
Assert-GameNotRunning 'installing'

$changes = New-Object System.Collections.Generic.List[string]
function Step([string]$Text) {
    $changes.Add($Text)
    if ($WhatIf) { Write-Host "What if: $Text" }
}

# Always build from sources: an existing DLL may be from before the last update of this folder. A failed build stops
# here, before anything in the game folder is touched.
if ($fromSources) {
    if ($WhatIf) { Write-Host 'What if: build MirageNet from the sources (scripts\build.ps1)' }
    else {
        try { & (Join-Path $PSScriptRoot 'build.ps1') }
        catch { throw ("The build failed, so nothing in the game folder was changed. " + $_.Exception.Message) }
        if (-not (Test-Path -LiteralPath $dll)) { throw "The build did not produce $dll; nothing in the game folder was changed." }
    }
}

# The encryption library must be the pinned file; checked before anything in the game folder is touched.
if (-not ($fromSources -and $WhatIf)) {
    if (-not (Test-Path -LiteralPath $bcSource)) {
        throw "$($script:BouncyCastleFile) is missing next to MirageNet.dll ($bcSource). Unzip the whole release ZIP (or run build.cmd for the sources). Nothing was changed."
    }
    $bcHave = Get-Sha256 $bcSource
    if ($bcHave -ne $script:BouncyCastleSha256) {
        throw "$bcSource is not the pinned $($script:BouncyCastleFile) (SHA-256 $bcHave, expected $($script:BouncyCastleSha256)). Nothing was changed."
    }
}

$config = Join-Path $GameDir $configName
$dataDir = Join-Path $GameDir 'MirageNet'
$manifestPath = Join-Path $dataDir 'install.json'

# A config backup recorded by an earlier install stays recorded, so a reinstall doesn't lose track of it.
$backupName = $null
$old = Read-InstallManifest $manifestPath

# An existing BouncyCastle.Cryptography.dll is MirageNet's own, and replaced like MirageNet.dll (so a release with a
# new pin updates it), only when the file itself shows it: the install record lists it as MirageNet's (not
# pre-existing) with the same SHA-256, or MirageNet was here before (a record or MirageNet.dll) and the file is one of
# MirageNet's published pins (a hand install). A file recorded as pre-existing, or the exact current pin with no
# MirageNet here, belongs to someone else (another mod) and is kept as it is and recorded as pre-existing, so
# uninstall leaves it. Any other file stops the install before anything is changed: it is never overwritten or moved.
# Same rule as install.sh.
$bcTarget = Join-Path $GameDir $script:BouncyCastleFile
$bcPreExisting = $false
$bcOldEntry = $null
if ($old) { $bcOldEntry = @($old.files) | Where-Object { $_.path -eq $script:BouncyCastleFile } | Select-Object -First 1 }
if (Test-Path -LiteralPath $bcTarget) {
    $bcThere = Get-Sha256 $bcTarget
    $bcRecordedPre = [bool]($bcOldEntry -and $bcOldEntry.preExisting)
    $bcRecordedSha = ''
    if ($bcOldEntry -and $bcOldEntry.sha256) { $bcRecordedSha = ([string]$bcOldEntry.sha256).ToLowerInvariant() }
    $bcMirageHere = [bool]($old -or (Test-Path -LiteralPath (Join-Path $GameDir 'MirageNet.dll')))
    if ($bcRecordedPre) {
        if ($bcThere -ne $script:BouncyCastleSha256) {
            throw "$bcTarget belongs to another mod (it was there before MirageNet) and has changed (SHA-256 $bcThere, expected $($script:BouncyCastleSha256)). Nothing was changed; move it away (or remove that mod) and install again."
        }
        $bcPreExisting = $true
    } elseif ($bcRecordedSha -and $bcThere -eq $bcRecordedSha) {
        # MirageNet's own, as recorded
    } elseif ($bcMirageHere -and ($script:BouncyCastlePublishedSha256 -contains $bcThere)) {
        # MirageNet's own, installed by hand or recorded before the record listed it
    } elseif (-not $bcMirageHere -and $bcThere -eq $script:BouncyCastleSha256) {
        $bcPreExisting = $true
    } else {
        throw "$bcTarget is already there and is not one MirageNet installed (SHA-256 $bcThere; this MirageNet needs $($script:BouncyCastleSha256)). It may belong to another mod. Nothing was changed; move it away (or remove that mod) and install again."
    }
}
if ($old -and (Test-BackupName $old.configBackup) -and (Test-Path -LiteralPath (Join-Path $GameDir $old.configBackup))) { $backupName = $old.configBackup }
$configIsMine = (Test-Path -LiteralPath $config) -and (Select-String -LiteralPath $config -SimpleMatch 'MirageNet.Loader' -Quiet)
# No install record (the MirageNet folder was removed) but MirageNet's config in place: the config it replaced is the
# newest backup an earlier install made, so that one is recorded again and uninstall still puts it back.
if (-not $old -and $configIsMine) {
    $earlier = Get-ChildItem -LiteralPath $GameDir -Filter "$configName.bak-*" -File | Where-Object { Test-BackupName $_.Name } |
        Sort-Object Name -Descending | Select-Object -First 1
    if ($earlier) {
        $backupName = $earlier.Name
        Step "record the config backup $backupName from an earlier install again (the install record was gone)"
    }
}
if ((Test-Path -LiteralPath $config) -and -not $configIsMine) {
    if ($backupName) { Write-Warning "An earlier config backup stays on disk but is no longer recorded: $backupName" }
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $backupName = "$configName.bak-$stamp"
    $i = 2
    while (Test-Path -LiteralPath (Join-Path $GameDir $backupName)) { $backupName = "$configName.bak-$stamp-$i"; $i++ }
    Step "back up the existing config (not MirageNet's) to $backupName"
    if (-not $WhatIf) { Copy-FileSafely $config (Join-Path $GameDir $backupName) }
}

if (-not (Test-Path -LiteralPath $dataDir)) {
    Step 'create the folder MirageNet\ (settings, logs, install record)'
    if (-not $WhatIf) { New-Item -ItemType Directory $dataDir | Out-Null }
}
foreach ($pair in @(@($dll, 'MirageNet.dll'), @($bcSource, $script:BouncyCastleFile), @($configSource, $configName))) {
    if ($bcPreExisting -and $pair[1] -eq $script:BouncyCastleFile) {
        Step "keep the existing $($script:BouncyCastleFile) (the pinned file, there before MirageNet; uninstall leaves it)"
        continue
    }
    $target = Join-Path $GameDir $pair[1]
    $verb = 'add'
    if (Test-Path -LiteralPath $target) { $verb = 'replace' }
    Step "$verb $($pair[1])"
    if (-not $WhatIf) { Copy-FileSafely $pair[0] $target }
}
Step 'write the install record MirageNet\install.json'

if ($WhatIf) {
    Write-Host ''
    Write-Host "Dry run (-WhatIf): nothing was changed in $GameDir." -ForegroundColor Yellow
    return
}

$buildId = [System.Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $GameDir 'MirageNet.dll')).ProductVersion
if (-not $buildId) { $buildId = $null }
$exeInfo = $null
if ($exeBuild) {
    $exeInfo = [ordered]@{
        timeDateStamp = ('0x{0:X8}' -f $exeBuild.TimeDateStamp)
        sizeOfImage = ('0x{0:X8}' -f $exeBuild.SizeOfImage)
        supported = $exeBuild.Supported
    }
}
$bcEntry = [ordered]@{ path = $script:BouncyCastleFile; sha256 = (Get-Sha256 $bcTarget) }
if ($bcPreExisting) { $bcEntry.preExisting = $true }
$installedFrom = 'release package'
if ($fromSources) { $installedFrom = 'sources' }
$manifest = [ordered]@{
    format = 1
    version = $version
    buildId = $buildId
    installedFrom = $installedFrom
    installedAt = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    gameExe = $exeInfo
    files = @(
        [ordered]@{ path = 'MirageNet.dll'; sha256 = (Get-Sha256 (Join-Path $GameDir 'MirageNet.dll')) },
        $bcEntry,
        [ordered]@{ path = $configName; sha256 = (Get-Sha256 $config) }
    )
    configBackup = $backupName
}
$tmp = $manifestPath + '.miragenet-tmp'
[System.IO.File]::WriteAllText($tmp, ($manifest | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding($false)))
Move-FileIntoPlace $tmp $manifestPath

Write-Host ''
Write-Host "MirageNet installed into $GameDir" -ForegroundColor Green
$changes | ForEach-Object { Write-Host "  - $_" }
if ($backupName) { Write-Host "The previous config is kept as $backupName; uninstall.cmd puts it back. If another mod needs it, its settings must be merged by hand." }
Write-Host 'Start Birth by Sleep from Steam as usual. To play together, go to the Mirage Arena, use the terminal and choose'
Write-Host 'Mirage Link: one player hosts, the others join. (Ctrl+F12 shows the same as a window.)'
Write-Host "Logs:     $GameDir\MirageNet\logs\MirageNet.log"
Write-Host "Settings: $GameDir\MirageNet\MirageNet.ini (created on first start)"
Write-Host 'If Windows Firewall asks about KINGDOM HEARTS when you host on LAN, allow it on private networks.'
Write-Host 'To remove MirageNet, run uninstall.cmd.'
