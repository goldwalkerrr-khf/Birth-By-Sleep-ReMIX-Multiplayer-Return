# Repository safety check: run before every push (CI runs it too).
#   - No game files or anything derived from the game (disassembly, decompiled code, dumps, extracted data).
#   - No large or binary files.
#   - No personal data: Steam IDs, e-mail addresses, Windows profile paths, OneDrive paths, and any string listed in
#     the untracked file .private-strings.txt (one entry per line: your name, Steam name, Windows user name...).
# Exit code 0 = clean, 1 = problems found.
param([string]$Root)

$ErrorActionPreference = 'Stop'
if (-not $Root) { $Root = (Resolve-Path (Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) '..')).Path }
Set-Location -LiteralPath $Root

$forbiddenExtensions = @('.iso', '.cso', '.chd', '.pbp', '.elf', '.prx', '.bin', '.dat', '.pkg', '.hed', '.arc', '.at3',
    '.pmf', '.mp4', '.tm2', '.l2d', '.pak', '.asm', '.c', '.h', '.pkl', '.dmp', '.mdmp', '.dll', '.exe', '.pdb', '.gpr',
    '.nupkg', '.png', '.jpg', '.jpeg', '.webp', '.bmp', '.wav', '.ogg', '.zip', '.7z', '.rar')
$maxBytes = 1MB
$allowedEmails = @('noreply@anthropic.com', 'noreply@miragenet.invalid')

# Runs git ls-files in the current folder and returns the paths it lists. -z and core.quotePath=false make git print
# every name as it is (UTF-8, NUL-separated); by default it prints names with non-ASCII bytes, quotes or control
# characters quoted with octal escapes, which match no file. The output is read as UTF-8 whatever the console's code
# page is.
function Get-GitPaths([string]$ListArgs) {
    $git = Get-Command git -CommandType Application -ErrorAction Stop | Select-Object -First 1
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $git.Path
    $psi.Arguments = '-c core.quotePath=false ls-files -z ' + $ListArgs
    $psi.WorkingDirectory = (Get-Location).Path
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.StandardOutputEncoding = New-Object System.Text.UTF8Encoding($false)
    $p = [System.Diagnostics.Process]::Start($psi)
    $out = $p.StandardOutput.ReadToEnd()
    $p.WaitForExit()
    if ($p.ExitCode -ne 0) { throw "git ls-files $ListArgs failed (exit $($p.ExitCode))." }
    return @($out.Split([char]0) | Where-Object { $_ })
}

# Files that would be committed: tracked + untracked-but-not-ignored. Tracked files deleted from the work tree are
# skipped; any other listed path that can't be found is reported, so no file goes unchecked without a message.
# Sparse checkouts are not supported: their skip-worktree entries are listed but not on disk, so they are reported
# as not found.
# Outside git: everything except bin/, deps/ (the third-party package scripts/build.ps1 downloads) and .git/.
# -Force everywhere: without it, PowerShell on Linux and macOS skips dotfiles (.gitattributes) and Windows hidden files.
$files = @()
$missing = @()
$inGit = $false
try { $null = git rev-parse --is-inside-work-tree 2>$null; $inGit = ($LASTEXITCODE -eq 0) } catch { }
if ($inGit) {
    $deleted = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    foreach ($d in (Get-GitPaths '--deleted')) { [void]$deleted.Add($d) }
    $listed = @(Get-GitPaths '--cached --others --exclude-standard' | Where-Object { -not $deleted.Contains($_) })
    $files = @($listed | Where-Object { Test-Path -LiteralPath $_ })
    $missing = @($listed | Where-Object { -not (Test-Path -LiteralPath $_) })
} else {
    $files = Get-ChildItem -Recurse -File -Force | Where-Object { $_.FullName.Substring($Root.Length) -notmatch '(^|[\\/])(bin|deps|\.git)[\\/]' } |
        ForEach-Object { $_.FullName.Substring($Root.Length).TrimStart('\', '/') }
}

$private = @()
$privateFile = Join-Path $Root '.private-strings.txt'
if (Test-Path -LiteralPath $privateFile) {
    $private = Get-Content -LiteralPath $privateFile | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') }
}

$patterns = @(
    @{ Name = 'Steam ID'; Regex = '\b7656119\d{10}\b' },
    @{ Name = 'Windows profile path'; Regex = '[A-Za-z]:[\\/]+Users[\\/]+(?!<|Public[\\/]|Default[\\/]|you[\\/])[^\\/<>"''\s]+' },
    @{ Name = 'OneDrive path'; Regex = '[\\/]OneDrive[\\/ -]' },
    @{ Name = 'e-mail address'; Regex = '[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}' }
)

$problems = New-Object System.Collections.Generic.List[string]
foreach ($f in $missing) { $problems.Add("$f : listed by git but not found, so it could not be checked") }
foreach ($f in $files) {
    $path = Join-Path $Root $f
    $ext = [System.IO.Path]::GetExtension($f).ToLowerInvariant()
    if ($forbiddenExtensions -contains $ext) { $problems.Add("$f : file type '$ext' is not allowed in this repository"); continue }
    $len = (Get-Item -LiteralPath $path -Force).Length
    if ($len -gt $maxBytes) { $problems.Add("$f : larger than 1 MB"); continue }
    $bytes = [System.IO.File]::ReadAllBytes($path)
    $probe = [Math]::Min($bytes.Length, 8000)
    for ($i = 0; $i -lt $probe; $i++) { if ($bytes[$i] -eq 0) { $problems.Add("$f : binary file"); break } }
    if ($problems.Count -gt 0 -and $problems[$problems.Count - 1] -eq "$f : binary file") { continue }

    $text = [System.Text.Encoding]::UTF8.GetString($bytes)
    $isChecker = ($f -replace '\\', '/') -eq 'tools/check-repo.ps1'
    foreach ($p in $patterns) {
        if ($isChecker) { continue }
        foreach ($m in [regex]::Matches($text, $p.Regex)) {
            if ($p.Name -eq 'e-mail address') {
                $v = $m.Value.ToLowerInvariant()
                if ($allowedEmails -contains $v -or $v.EndsWith('@users.noreply.github.com') -or $v.EndsWith('@example.com')) { continue }
            }
            $line = ($text.Substring(0, $m.Index) -split "`n").Count
            $problems.Add("$f`:$line : looks like a $($p.Name)")
        }
    }
    foreach ($s in $private) {
        if ($text.IndexOf($s, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $problems.Add("$f : contains an entry from .private-strings.txt") }
    }
}

if ($problems.Count -eq 0) {
    Write-Host ("check-repo: OK ({0} files checked{1})" -f $files.Count, $(if ($private.Count) { ", $($private.Count) private strings" } else { '' })) -ForegroundColor Green
    exit 0
}
Write-Host "check-repo: $($problems.Count) problem(s) found:" -ForegroundColor Red
$problems | ForEach-Object { Write-Host "  $_" }
exit 1
