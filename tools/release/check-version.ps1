# Version check: the version in src/Mod.cs must have a section in CHANGELOG.md (CI runs this on every push and pull
# request, so a version bump without a changelog entry fails).
#   tools\release\check-version.ps1                      Mod.Version needs a "## [<version>]" section in CHANGELOG.md
#   tools\release\check-version.ps1 -Tag v0.1.0          ...and the tag must be "v" + Mod.Version (release workflow)
#   tools\release\check-version.ps1 -NotesOut <file>     ...and that section's text is written to <file>; the release
#                                                        workflow uses it as the release notes
# Exit code 0 = OK, 1 = a check failed. CHANGELOG.md is the single source of release notes (docs/RELEASING.md).
param([string]$Tag, [string]$NotesOut)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
function Fail([string]$Message) { Write-Host "check-version: $Message" -ForegroundColor Red; exit 1 }

$modPath = Join-Path (Join-Path $repo 'src') 'Mod.cs'
if (-not (Test-Path -LiteralPath $modPath)) { Fail 'src/Mod.cs not found.' }
$m = [regex]::Match([System.IO.File]::ReadAllText($modPath), 'public\s+const\s+string\s+Version\s*=\s*"([^"]*)"')
if (-not $m.Success) { Fail 'no "public const string Version" found in src/Mod.cs.' }
$version = $m.Groups[1].Value
if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$') { Fail "Mod.Version '$version' is not of the form X.Y.Z." }

if ($PSBoundParameters.ContainsKey('Tag') -and $Tag -cne "v$version") {
    Fail "the tag '$Tag' does not match Mod.Version $version (expected v$version)."
}

$changelogPath = Join-Path $repo 'CHANGELOG.md'
if (-not (Test-Path -LiteralPath $changelogPath)) { Fail 'CHANGELOG.md not found.' }
$lines = [System.IO.File]::ReadAllText($changelogPath).Replace("`r", '') -split "`n"

# The section runs from "## [<version>]" (optionally followed by " - <date>") to the next "## " heading or the link
# definitions at the end of the file.
$heading = '^## \[' + [regex]::Escape($version) + '\](\s|$)'
$start = -1
for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i] -cmatch $heading) { $start = $i; break } }
if ($start -lt 0) {
    Fail "CHANGELOG.md has no '## [$version]' section. When changing Mod.Version, move the [Unreleased] entries into a section for the new version."
}
$end = $lines.Count
for ($i = $start + 1; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -cmatch '^## ' -or $lines[$i] -cmatch '^\[[^\]]+\]:\s') { $end = $i; break }
}
$first = $start + 1
$last = $end - 1
while ($first -le $last -and -not $lines[$first].Trim()) { $first++ }
while ($last -ge $first -and -not $lines[$last].Trim()) { $last-- }
if ($first -gt $last) { Fail "the '## [$version]' section of CHANGELOG.md is empty." }
$section = ($lines[$first..$last] -join "`n") + "`n"

if ($NotesOut) {
    $path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($NotesOut)
    New-Item -ItemType Directory -Force (Split-Path -Parent $path) | Out-Null
    [System.IO.File]::WriteAllText($path, $section, (New-Object System.Text.UTF8Encoding($false)))
}

$what = "Mod.Version $version has a CHANGELOG.md section"
if ($PSBoundParameters.ContainsKey('Tag')) { $what += " and matches the tag $Tag" }
if ($NotesOut) { $what += "; notes written to $NotesOut" }
Write-Host "check-version: OK ($what)" -ForegroundColor Green
exit 0
