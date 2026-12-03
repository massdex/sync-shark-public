# Requires Windows, PowerShell 7.4+, and the .NET 8 SDK.
param([Parameter(Mandatory)][string]$Repository, [Parameter(Mandatory)][string]$BuildRoot,
      [Parameter(Mandatory)][string]$OutputDirectory, [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$SourceCommit,
      [Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
$project = Join-Path $Repository 'apps/SyncShark.Desktop/SyncShark.Desktop.csproj'
$lock = Join-Path $PSScriptRoot 'desktop-win-x64.lock.json'
# Keep the SDK-patch-specific ILLink analyzer out of this untrimmed, locked packaging restore.
& dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableSingleFileAnalyzer=false -p:IncludeNativeLibrariesForSelfExtract=true -p:RestoreLockedMode=true "-p:NuGetLockFilePath=$lock" "-p:Version=$Version" "-p:SyncSharkSourceRevision=$SourceCommit" --artifacts-path (Join-Path $BuildRoot 'desktop-build') -o $OutputDirectory | Out-Host
if ($LASTEXITCODE) { throw "Desktop publish failed: $LASTEXITCODE" }
