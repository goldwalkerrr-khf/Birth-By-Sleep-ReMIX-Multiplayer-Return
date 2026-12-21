# Builds MirageNet with the C# compiler that ships with Windows (.NET Framework 4.x). No SDK needed.
#   build.cmd           build bin\MirageNet.dll and bin\MirageNet.Tests.exe
#   build.cmd -Test     build, then run the network test-suite
# (build.cmd at the repository root runs this script, scripts\build.ps1.)
param([switch]$Test)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot   # the repository root (this script lives in scripts\)
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "C# compiler not found at $csc (.NET Framework 4.x is required)" }

$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null

$sources = Get-ChildItem -Recurse -Filter *.cs (Join-Path $root 'src') | ForEach-Object { $_.FullName }
$common = @('/nologo', '/platform:x64', '/unsafe', '/optimize+', '/warn:4', '/langversion:5',
            '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll')

# Build id: a hash of the sources, compared in the network handshake so different builds refuse to connect. Line
# endings are ignored, so a git checkout and a downloaded ZIP of the same code get the same id.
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
