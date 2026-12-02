# Requires Windows, PowerShell 7.4+, and the .NET 8 SDK.
param([Parameter(Mandatory)][string]$Repository, [Parameter(Mandatory)][string]$BuildRoot,
      [Parameter(Mandatory)][string]$OutputDirectory, [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$SourceCommit,
      [Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
$project = Join-Path $Repository 'apps/SyncShark.Desktop/SyncShark.Desktop.csproj'
$lock = Join-Path $PSScriptRoot 'desktop-win-x64.lock.json'
& dotnet publish $project -c Release -r win-x64 --self-contained false -p:RestoreLockedMode=true "-p:NuGetLockFilePath=$lock" "-p:Version=$Version" "-p:SyncSharkSourceRevision=$SourceCommit" --artifacts-path (Join-Path $BuildRoot 'desktop-build') -o $OutputDirectory | Out-Host
if ($LASTEXITCODE) { throw "Desktop publish failed: $LASTEXITCODE" }
