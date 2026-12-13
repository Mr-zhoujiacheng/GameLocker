[CmdletBinding()]
param([Parameter(Mandatory)][string]$SourceDirectory)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $SourceDirectory).Path
$commit = git -C $source rev-parse HEAD
if ($commit -ne '90d9568d576d93ebb2d6c1c207596d21e9900651') { throw 'Expected OptiScaler v0.9.5.' }
$modules = git -C $source submodule status
if ($LASTEXITCODE -or $modules.Count -ne 7 -or ($modules | Where-Object { !$_.StartsWith(' ') })) {
    throw 'Check out all pinned submodules first.'
}
$menu = Join-Path $source 'OptiScaler\menu\menu_common.cpp'
$text = [IO.File]::ReadAllText($menu)
$anchor = 'static float fontSize = 14.0f;'
$render = '    auto currentFeature = state.currentFeature;'
if (!$text.Contains($anchor) -or !$text.Contains($render)) { throw 'Unexpected menu source.' }
if (!$text.Contains('GameLockerUpscaler::Poll')) {
    $text = $text.Replace($anchor, "#include ""GameLockerUpscaler.h""`n$anchor")
    $text = $text.Replace($render, "$render`n    GameLockerUpscaler::Poll(_ffxUpscalerIndex);")
    [IO.File]::WriteAllText($menu, $text)
}
Copy-Item -LiteralPath "$PSScriptRoot\GameLockerUpscaler.h" -Destination (Split-Path $menu)
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = & $vswhere -latest -version '[17.0,18.0)' -products '*' -find 'MSBuild\Current\Bin\amd64\MSBuild.exe' | Select-Object -First 1
if (!$msbuild) { throw 'VS 2022 Build Tools with x64 C++ required.' }
& $msbuild "$source\OptiScaler.sln" /p:Configuration=Release /p:Platform=x64 /p:PostBuildEventUseInBuild=false /p:CL_MPCount=6 /verbosity:minimal
if ($LASTEXITCODE) { throw 'Native build failed.' }
Get-FileHash -LiteralPath "$source\x64\Release\OptiScaler.dll"
