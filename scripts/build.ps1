# Builds MirageNet with the C# compiler that ships with Windows (.NET Framework 4.x). No SDK needed.
#   build.cmd           build bin\MirageNet.dll and bin\MirageNet.Tests.exe
#   build.cmd -Test     build, then run the network test-suite
#   build.cmd -DepsOnly only fetch and check the third-party DLL (below) into bin\, without compiling
# (build.cmd at the repository root runs this script, scripts\build.ps1.)
#
# Third-party code: BouncyCastle.Cryptography (MIT), for the LAN and direct-IP encryption. It is never committed.
# The first build downloads its NuGet package from nuget.org into deps\ (ignored by git), checks the package's
# SHA-256 and the SHA-256 of lib/net461/BouncyCastle.Cryptography.dll inside it against the pins in
# src\Core\Dependencies.cs, and copies the DLL to bin\. Any failed download or mismatch stops the build. Later builds
# use the file in deps\ and need no network; to build offline, put the .nupkg there by hand (docs/INSTALL.md).
# MIRAGENET_DEPS_URL replaces the download address, for tests and offline mirrors; the pinned hashes always apply.
param([switch]$Test, [switch]$DepsOnly)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot   # the repository root (this script lives in scripts\)
$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null

function Get-Sha256Hex([byte[]]$Bytes) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return (-join ($sha.ComputeHash($Bytes) | ForEach-Object { $_.ToString('x2') })) }
    finally { $sha.Dispose() }
}

# The pins, read from the source file that carries them (so they are part of the build id).
$depsCs = [System.IO.File]::ReadAllText((Join-Path (Join-Path (Join-Path $root 'src') 'Core') 'Dependencies.cs'))
function Get-Pin([string]$Name, [string]$Pattern) {
    $m = [regex]::Match($depsCs, 'const\s+string\s+' + $Name + '\s*=\s*"([^"]*)"')
    if (-not $m.Success -or $m.Groups[1].Value -notmatch ('^' + $Pattern + '$')) {
        throw "src\Core\Dependencies.cs: $Name is missing or malformed (expected $Pattern)."
    }
    return $m.Groups[1].Value
}
$bcVersion = Get-Pin 'BouncyCastlePackageVersion' '[0-9]+\.[0-9]+\.[0-9]+'
$bcPackagePin = Get-Pin 'BouncyCastlePackageSha256' '[0-9a-f]{64}'
$bcDllPin = Get-Pin 'BouncyCastleDllSha256' '[0-9a-f]{64}'
$bcFile = 'BouncyCastle.Cryptography.dll'
$nupkgName = "bouncycastle.cryptography.$bcVersion.nupkg"
$deps = Join-Path $root 'deps'
$nupkg = Join-Path $deps $nupkgName
$url = $env:MIRAGENET_DEPS_URL
if (-not $url) { $url = "https://api.nuget.org/v3-flatcontainer/bouncycastle.cryptography/$bcVersion/$nupkgName" }

New-Item -ItemType Directory -Force $deps | Out-Null
if (Test-Path -LiteralPath $nupkg) {
    Write-Host "Using deps\$nupkgName (downloaded earlier or placed by hand)"
} else {
    Write-Host "Downloading $nupkgName from $url ..."
    $partial = "$nupkg.partial"
    $savedProgress = $ProgressPreference
    try {
        # Windows PowerShell 5.1 may still default to TLS 1.0; nuget.org needs TLS 1.2 or later.
        if ($PSVersionTable.PSEdition -ne 'Core') {
            [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor [System.Net.SecurityProtocolType]::Tls12
        }
        $ProgressPreference = 'SilentlyContinue'
        Invoke-WebRequest -Uri $url -OutFile $partial -UseBasicParsing -TimeoutSec 120
    } catch {
        if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial -Force }
        throw ("BouncyCastle download failed: could not get $url ($($_.Exception.Message)). To build offline, get " +
               "$nupkgName elsewhere (from nuget.org) and put it in deps\ in the repository (docs/INSTALL.md).")
    } finally { $ProgressPreference = $savedProgress }
    $got = Get-Sha256Hex ([System.IO.File]::ReadAllBytes($partial))
    if ($got -ne $bcPackagePin) {
        Remove-Item -LiteralPath $partial -Force
        throw "BouncyCastle package hash mismatch: the download from $url has SHA-256 $got, but the pinned SHA-256 is $bcPackagePin. Nothing was kept."
    }
    Move-Item -LiteralPath $partial -Destination $nupkg
}
$have = Get-Sha256Hex ([System.IO.File]::ReadAllBytes($nupkg))
if ($have -ne $bcPackagePin) {
    throw ("BouncyCastle package hash mismatch: deps\$nupkgName has SHA-256 $have, but the pinned SHA-256 is $bcPackagePin. " +
           'Delete that file to download it again, or put the right file there.')
}

# The DLL inside the package (a ZIP), checked against its own pin before anything is copied.
Add-Type -AssemblyName System.IO.Compression
$stream = [System.IO.File]::OpenRead($nupkg)
try {
    $archive = New-Object System.IO.Compression.ZipArchive($stream, [System.IO.Compression.ZipArchiveMode]::Read)
    $entry = $archive.GetEntry("lib/net461/$bcFile")
    if (-not $entry) { throw "BouncyCastle DLL hash mismatch: deps\$nupkgName holds no lib/net461/$bcFile." }
    $ms = New-Object System.IO.MemoryStream
    $es = $entry.Open()
    try { $es.CopyTo($ms) } finally { $es.Dispose() }
    $dllBytes = $ms.ToArray()
    $archive.Dispose()
}
finally { $stream.Dispose() }
$dllHash = Get-Sha256Hex $dllBytes
if ($dllHash -ne $bcDllPin) {
    throw "BouncyCastle DLL hash mismatch: lib/net461/$bcFile in deps\$nupkgName has SHA-256 $dllHash, but the pinned SHA-256 is $bcDllPin. Nothing was copied."
}
$bcTarget = Join-Path $bin $bcFile
if (-not (Test-Path -LiteralPath $bcTarget) -or (Get-Sha256Hex ([System.IO.File]::ReadAllBytes($bcTarget))) -ne $bcDllPin) {
    [System.IO.File]::WriteAllBytes($bcTarget, $dllBytes)
}
Write-Host "BouncyCastle.Cryptography $bcVersion OK (SHA-256 $bcDllPin)"
if ($DepsOnly) { Write-Host "Dependencies OK -> $bin"; return }

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "C# compiler not found at $csc (.NET Framework 4.x is required)" }

$sources = Get-ChildItem -Recurse -Filter *.cs (Join-Path $root 'src') | ForEach-Object { $_.FullName }
$common = @('/nologo', '/platform:x64', '/unsafe', '/optimize+', '/warn:4', '/langversion:5',
            '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
            "/r:$bcTarget")

# Build id: a hash of the sources, compared in the network handshake so different builds refuse to connect. Line
# endings are ignored, so a git checkout and a downloaded ZIP of the same code get the same id. The BouncyCastle pins
# live in src\Core\Dependencies.cs, so a different BouncyCastle file also means a different build id.
$srcRoot = Join-Path $root 'src'
$names = [string[]]($sources | ForEach-Object { $_.Substring($srcRoot.Length + 1).Replace('\', '/') })
[Array]::Sort($names, [StringComparer]::Ordinal)
$text = New-Object System.Text.StringBuilder
foreach ($name in $names) {
    $content = [System.IO.File]::ReadAllText((Join-Path $srcRoot $name)).Replace("`r", '')
    [void]$text.Append($name).Append("`n").Append($content).Append("`n")
}
$sha = [System.Security.Cryptography.SHA256]::Create()
$hash = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($text.ToString()))
$buildId = -join ($hash[0..5] | ForEach-Object { $_.ToString('x2') })
$buildInfo = Join-Path $bin 'BuildInfo.cs'
Set-Content -LiteralPath $buildInfo -Encoding ASCII -Value "[assembly: System.Reflection.AssemblyInformationalVersion(`"$buildId`")]"

Write-Host "Compiling MirageNet.dll ($($sources.Count) files, build $buildId)..."
& $csc @common '/target:library' "/out:$bin\MirageNet.dll" "/doc:$bin\MirageNet.xml" @sources $buildInfo
if ($LASTEXITCODE -ne 0) { throw "MirageNet.dll failed to compile" }

Write-Host "Compiling MirageNet.Tests.exe..."
$tests = Get-ChildItem -Filter *.cs (Join-Path $root 'tests') | ForEach-Object { $_.FullName }
& $csc @common '/target:exe' "/out:$bin\MirageNet.Tests.exe" "/r:$bin\MirageNet.dll" @tests
if ($LASTEXITCODE -ne 0) { throw "MirageNet.Tests.exe failed to compile" }

Write-Host "Build OK -> $bin"
if ($Test) {
    Push-Location $bin
    try { & .\MirageNet.Tests.exe; if ($LASTEXITCODE -ne 0) { throw "tests failed" } }
    finally { Pop-Location }
}
