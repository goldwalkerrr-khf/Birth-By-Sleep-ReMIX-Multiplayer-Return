# Removes MirageNet from the game folder, using the install record (MirageNet\install.json) that install.cmd writes.
#   uninstall.cmd                   double-clicked (no arguments, in a console window): the guided mode, as for
#                                   install.cmd (a menu, the game found through Steam, the plan, then y/N)
#   uninstall.cmd -GameDir "<dir>"  no questions: remove MirageNet's three files, put back a config backed up at
#                                   install time, and keep MirageNet\ (settings, logs, research dumps)
#   uninstall.cmd -Purge            also remove MirageNet\
#   uninstall.cmd -WhatIf           list every change without making any
#   uninstall.cmd -RestoreBackup    without an install record (a manual install): also restore the newest
#                                   "...exe.config.bak-*" backup
# Only files that are identifiably MirageNet's are removed; anything else is kept, and the summary says so.
param([string]$GameDir, [switch]$Purge, [switch]$RestoreBackup, [switch]$WhatIf)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot   # the repository (or release package) root; this script lives in scripts\
. (Join-Path $PSScriptRoot 'common.ps1')
# No arguments in a console where someone can answer: the guided mode (see install.ps1). Otherwise no questions.
if (Use-GuidedMode ($PSBoundParameters.Count + $args.Count)) { Invoke-Guided -ScriptsDir $PSScriptRoot -RepoRoot $root -Default '2'; return }
$GameDir = Find-GameDir -Explicit $GameDir -RepoRoot $root
$configName = "$($script:GameExeName).config"
Assert-GameNotRunning 'uninstalling'

$removed = New-Object System.Collections.Generic.List[string]
$restored = New-Object System.Collections.Generic.List[string]
$kept = New-Object System.Collections.Generic.List[string]
function Act([string]$Text) { if ($WhatIf) { Write-Host "What if: $Text" } }

# Removes a folder and everything in it without going through links: a junction or symbolic link (a reparse point),
# the folder itself or anything inside it, is removed as a link only, and what it points to is left as it is. Windows
# PowerShell 5.1's Remove-Item -Recurse would also delete the contents of the folder a link points to.
function Remove-TreeNoFollow([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
        if ($item.PSIsContainer) { [System.IO.Directory]::Delete($item.FullName, $false) }
        else { [System.IO.File]::Delete($item.FullName) }
    } elseif ($item.PSIsContainer) {
        foreach ($child in @(Get-ChildItem -LiteralPath $item.FullName -Force)) { Remove-TreeNoFollow $child.FullName }
        Remove-Item -LiteralPath $item.FullName -Force
    } else {
        Remove-Item -LiteralPath $item.FullName -Force
    }
}

$dll = Join-Path $GameDir 'MirageNet.dll'
$config = Join-Path $GameDir $configName
$dataDir = Join-Path $GameDir 'MirageNet'
$manifestPath = Join-Path $dataDir 'install.json'
$manifest = Read-InstallManifest $manifestPath
if (-not $manifest) { Write-Host 'No install record (MirageNet\install.json) found; only files that are clearly MirageNet''s are removed.' }

# MirageNet.dll: the one recorded at install (same SHA-256), or, without a record, an assembly named MirageNet.
$dllIsMine = $false
if (Test-Path -LiteralPath $dll) {
    $mine = $false
    $why = ''
    if ($manifest) {
        $entry = @($manifest.files) | Where-Object { $_.path -eq 'MirageNet.dll' } | Select-Object -First 1
        if ($entry -and $entry.sha256 -eq (Get-Sha256 $dll)) { $mine = $true }
        else { $why = 'it is not the MirageNet.dll recorded at install (different SHA-256)' }
    } else {
        try { $mine = ([System.Reflection.AssemblyName]::GetAssemblyName($dll).Name -eq 'MirageNet') } catch { }
        if (-not $mine) { $why = 'it is not a MirageNet assembly' }
    }
    $dllIsMine = $mine
    if ($mine) {
        Act 'remove MirageNet.dll'
        if (-not $WhatIf) { Remove-Item -LiteralPath $dll -Force }
        $removed.Add('MirageNet.dll')
    } else {
        Write-Warning "Keeping MirageNet.dll: $why. Delete it by hand if you are sure it is not needed."
        $kept.Add("MirageNet.dll ($why)")
    }
}

# BouncyCastle.Cryptography.dll: the one recorded at install (same SHA-256), or, without any record (a manual
# install), the exact file MirageNet ships (the pinned SHA-256) next to a MirageNet assembly found above. A record
# without an entry for it comes from a version that did not install it, and an entry marked preExisting means the file
# was there before MirageNet: both stay. So does the pinned file without MirageNet next to it, as install treats it:
# it may be another mod's copy.
$bcName = $script:BouncyCastleFile
$bcDll = Join-Path $GameDir $bcName
if (Test-Path -LiteralPath $bcDll) {
    $mine = $false
    $why = ''
    $have = Get-Sha256 $bcDll
    if ($manifest) {
        $entry = @($manifest.files) | Where-Object { $_.path -eq $bcName } | Select-Object -First 1
        if ($entry -and $entry.preExisting) { $why = 'it was there before MirageNet was installed' }
        elseif ($entry -and $entry.sha256 -eq $have) { $mine = $true }
        elseif ($entry) { $why = "it is not the $bcName recorded at install (different SHA-256)" }
        else { $why = 'the install record does not list it' }
    } else {
        if ($have -ne $script:BouncyCastleSha256) { $why = "it is not the $bcName MirageNet ships (different SHA-256)" }
        elseif (-not $dllIsMine) { $why = 'there is no install record and no MirageNet assembly next to it, so it may be another mod''s' }
        else { $mine = $true }
    }
    if ($mine) {
        Act "remove $bcName"
        if (-not $WhatIf) { Remove-Item -LiteralPath $bcDll -Force }
        $removed.Add($bcName)
    } else {
        Write-Warning "Keeping ${bcName}: $why. Delete it by hand if you are sure it is not needed."
        $kept.Add("$bcName ($why)")
    }
}

# The config: removed only if it is MirageNet's loader config.
$configIsMine = (Test-Path -LiteralPath $config) -and (Select-String -LiteralPath $config -SimpleMatch 'MirageNet.Loader' -Quiet)
if ($configIsMine) {
    Act "remove $configName"
    if (-not $WhatIf) { Remove-Item -LiteralPath $config -Force }
    $removed.Add($configName)
} elseif (Test-Path -LiteralPath $config) {
    $kept.Add("$configName (not MirageNet's)")
}

# A config backed up at install time goes back in place.
$backup = $null
if ($manifest) {
    if ($manifest.configBackup -and -not (Test-BackupName $manifest.configBackup)) {
        Write-Warning "Ignoring the config backup named in the install record ($($manifest.configBackup)): not a backup name the installer makes."
    } elseif ($manifest.configBackup) {
        if (Test-Path -LiteralPath (Join-Path $GameDir $manifest.configBackup)) { $backup = $manifest.configBackup }
        else { Write-Warning "The config backup recorded at install ($($manifest.configBackup)) is missing; nothing to restore." }
    }
} else {
    $newest = Get-ChildItem -LiteralPath $GameDir -Filter "$configName.bak-*" -File | Sort-Object Name -Descending | Select-Object -First 1
    if ($newest -and $RestoreBackup) { $backup = $newest.Name }
    elseif ($newest) {
        Write-Host "Found the config backup $($newest.Name). Without an install record it is not restored automatically; run uninstall.cmd -RestoreBackup to restore it."
        $kept.Add("$($newest.Name) (backup, not restored; use -RestoreBackup)")
    }
}
if ($backup) {
    if ((Test-Path -LiteralPath $config) -and -not $configIsMine) {
        Write-Warning "Not restoring $backup because $configName exists and is not MirageNet's."
        $kept.Add("$backup (backup, not restored because $configName exists)")
    } else {
        Act "restore $configName from $backup"
        if (-not $WhatIf) { Move-FileIntoPlace (Join-Path $GameDir $backup) $config }
        $restored.Add("$configName (from $backup)")
    }
}
# With a record, a backup the installer made that the record doesn't name (left by an install whose record was lost)
# is not restored, only listed, so the summary never says the folder is as before while one is left. Once the record
# is gone, -RestoreBackup restores the newest one, so only that one gets the hint, and only when this run removes the
# record (not under -WhatIf) and nothing was restored into a free config place.
if ($manifest) {
    $newestName = $null
    if (-not $WhatIf -and $restored.Count -eq 0 -and ($configIsMine -or -not (Test-Path -LiteralPath $config))) {
        # The one -RestoreBackup picks: the last in name order.
        $newestAll = Get-ChildItem -LiteralPath $GameDir -Filter "$configName.bak-*" -File | Sort-Object Name -Descending | Select-Object -First 1
        if ($newestAll) { $newestName = $newestAll.Name }
    }
    $unnamed = @(Get-ChildItem -LiteralPath $GameDir -Filter "$configName.bak-*" -File |
        Where-Object { (Test-BackupName $_.Name) -and $_.Name -ne $backup } | Sort-Object Name)
    foreach ($f in $unnamed) {
        $hint = ''
        if ($f.Name -eq $newestName) { $hint = '; run uninstall.cmd -RestoreBackup to restore it' }
        $kept.Add("$($f.Name) (backup the install record doesn't name, not restored$hint)")
    }
}

# MirageNet\: the install record goes; settings, logs and research dumps stay unless -Purge.
if (Test-Path -LiteralPath $dataDir) {
    if ($Purge) {
        Act 'remove the folder MirageNet\ and everything in it'
        if (-not $WhatIf) { Remove-TreeNoFollow $dataDir }
        $removed.Add('MirageNet\ (settings, logs, research dumps, install record)')
    } else {
        if (Test-Path -LiteralPath $manifestPath) {
            Act 'remove the install record MirageNet\install.json'
            if (-not $WhatIf) { Remove-Item -LiteralPath $manifestPath -Force }
            $removed.Add('MirageNet\install.json (install record)')
        }
        $left = @(Get-ChildItem -LiteralPath $dataDir -Force | Where-Object { $_.Name -ne 'install.json' })
        if ($left.Count -eq 0) {
            Act 'remove the empty folder MirageNet\'
            if (-not $WhatIf) { Remove-Item -LiteralPath $dataDir -Force }
            $removed.Add('MirageNet\ (empty)')
        } else {
            $kept.Add('MirageNet\ (settings, logs, research dumps; -Purge removes it)')
        }
    }
}

Write-Host ''
if ($WhatIf) { Write-Host "Dry run (-WhatIf): nothing was changed in $GameDir." -ForegroundColor Yellow }
elseif ($removed.Count -eq 0 -and $restored.Count -eq 0) { Write-Host "MirageNet was not found in $GameDir; nothing was removed." -ForegroundColor Yellow }
else { Write-Host "MirageNet uninstalled from $GameDir" -ForegroundColor Green }
$labels = @('Removed:  ', 'Restored: ', 'Kept:     ')
if ($WhatIf) { $labels = @('Would remove:  ', 'Would restore: ', 'Would keep:    ') }
foreach ($x in $removed) { Write-Host "  $($labels[0])$x" }
foreach ($x in $restored) { Write-Host "  $($labels[1])$x" }
foreach ($x in $kept) { Write-Host "  $($labels[2])$x" }
if (-not $WhatIf -and $manifest -and $kept.Count -eq 0) {
    Write-Host 'The game folder is as it was before MirageNet was installed.'
}
