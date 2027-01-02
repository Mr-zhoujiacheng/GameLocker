param(
    [string]$OutDir = "$PSScriptRoot\..\..\Resources\Frayxel"
)

$ErrorActionPreference = 'Stop'

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) {
    throw "vswhere.exe not found. Please install Visual Studio 2022 Build Tools (C++ workload)."
}
$vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vsPath) {
    throw "Visual Studio C++ x64 build tools not found."
}
$vcvars = Join-Path $vsPath "VC\Auxiliary\Build\vcvars64.bat"
if (-not (Test-Path $vcvars)) {
    throw "vcvars64.bat not found at $vcvars"
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$outExe = (Join-Path (Resolve-Path $OutDir) "FrayxelHost.exe")
$buildTmp = Join-Path $PSScriptRoot "obj"
New-Item -ItemType Directory -Force -Path $buildTmp | Out-Null

$src = Join-Path $PSScriptRoot "FrayxelHost.cpp"
$inc = $PSScriptRoot

$cmd = @"
call "$vcvars" >nul
cl /nologo /O2 /MT /EHsc /std:c++20 /permissive- /await:strict /DUNICODE /D_UNICODE /I"$inc" /Fo"$buildTmp\\" "$src" /Fe:"$outExe" /link /SUBSYSTEM:WINDOWS d3d11.lib dxgi.lib d3dcompiler.lib dwmapi.lib winmm.lib user32.lib gdi32.lib shell32.lib windowsapp.lib
"@

$batPath = Join-Path $buildTmp "build.cmd"
Set-Content -Path $batPath -Value $cmd -Encoding ASCII
& cmd.exe /c $batPath
if ($LASTEXITCODE -ne 0) {
    throw "FrayxelHost compilation failed with exit code $LASTEXITCODE"
}

Write-Host "Built $outExe ($( (Get-Item $outExe).Length ) bytes)"
