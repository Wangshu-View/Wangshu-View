param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$project = $PSScriptRoot
$env:VSLANG = '1033'
$vswhere = "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe"
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'MSVC x64 build tools are required to rebuild the native model.' }
$environment = & cmd.exe /d /s /c "`"$vs/VC/Auxiliary/Build/vcvars64.bat`" >nul && set"
foreach ($line in $environment) { if ($line -match '^([^=]+)=(.*)$') { [Environment]::SetEnvironmentVariable($matches[1], $matches[2], 'Process') } }
$cmake = "$vs/Common7/IDE/CommonExtensions/Microsoft/CMake/CMake/bin/cmake.exe"
$ninja = "$vs/Common7/IDE/CommonExtensions/Microsoft/CMake/Ninja/ninja.exe"
$build = Join-Path $project '../../artifacts/ink-modeler-native-build'
& $cmake -S $project -B $build -G Ninja "-DCMAKE_MAKE_PROGRAM=$ninja" "-DCMAKE_BUILD_TYPE=$Configuration" '-DCMAKE_CXX_FLAGS_DEBUG=/MTd /Z7 /Ob0 /Od /RTC1'
if ($LASTEXITCODE) { throw 'Native configuration failed' }
& $cmake --build $build --target WangshuInkModeler --parallel 4
if ($LASTEXITCODE) { throw 'Native build failed' }
$payload = Join-Path $project '../../src/Exhibit.App/Annotations/Native/win-x64'
New-Item -ItemType Directory -Path $payload -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $build 'WangshuInkModeler.dll') -Destination $payload
