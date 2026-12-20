# Builds MirageNet with the C# compiler that ships with Windows (.NET Framework 4.x). No SDK needed.
#   .\build.ps1            build bin\MirageNet.dll and bin\MirageNet.Tests.exe
#   .\build.ps1 -Test      build, then run the network test-suite
param([switch]$Test)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "C# compiler not found at $csc (.NET Framework 4.x is required)" }

$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null

$sources = Get-ChildItem -Recurse -Filter *.cs (Join-Path $root 'src') | ForEach-Object { $_.FullName }
$common = @('/nologo', '/platform:x64', '/unsafe', '/optimize+', '/warn:4', '/langversion:5',
            '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll')

Write-Host "Compiling MirageNet.dll ($($sources.Count) files)..."
& $csc @common '/target:library' "/out:$bin\MirageNet.dll" "/doc:$bin\MirageNet.xml" @sources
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
