param(
    [Parameter(Mandatory=$true)][string]$InputPath,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [string]$ConfigPath = (Join-Path $PSScriptRoot 'configs/all-presets.json')
)
$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools/cli-home'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.tools/nuget'
$sdk = Join-Path $projectRoot '.tools/dotnet/dotnet.exe'
& $sdk restore $PSScriptRoot --locked-mode --source (Join-Path $projectRoot 'artifacts/scanning-dependency')
if ($LASTEXITCODE -ne 0) { throw 'Offline dependency restore failed.' }
& $sdk run --project $PSScriptRoot -c Release --no-restore -- --batch $InputPath $OutputDirectory $ConfigPath
if ($LASTEXITCODE -ne 0) { throw 'Batch processing failed or was cancelled.' }
