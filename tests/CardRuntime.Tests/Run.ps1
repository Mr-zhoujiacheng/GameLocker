param([string]$OriginalOptiScaler)
$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -version '[17.0,18.0)' -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'VS 2022 C++ Build Tools required.' }
& "$vs\Common7\Tools\Launch-VsDevShell.ps1" -Arch amd64 -HostArch amd64 -SkipAutomaticLocation
$out = New-Item -ItemType Directory -Force "$PSScriptRoot\obj\fixture"
$fixture = Join-Path $out 'GameLockerCardFixture.exe'
& cl.exe /nologo /EHsc /std:c++20 "$PSScriptRoot\Fixture.cpp" user32.lib "/Fe:$fixture" "/Fo:$out\Fixture.obj"
if ($LASTEXITCODE) { throw 'Fixture compilation failed.' }
$paths = @($fixture)
if ($OriginalOptiScaler) { $paths += (Resolve-Path -LiteralPath $OriginalOptiScaler).Path }
& dotnet run --project $PSScriptRoot -p:NuGetAudit=false -- @paths
if ($LASTEXITCODE) { throw 'Card runtime tests failed.' }
