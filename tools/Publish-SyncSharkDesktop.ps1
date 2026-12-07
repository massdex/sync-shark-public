# Requires Windows, PowerShell 7.6+, and the .NET 10 SDK.
#Requires -Version 7.6
param([Parameter(Mandatory)][string]$Repository, [Parameter(Mandatory)][string]$BuildRoot,
      [Parameter(Mandatory)][string]$OutputDirectory, [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$SourceCommit,
      [Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
$project = Join-Path $Repository 'apps/SyncShark.Desktop/SyncShark.Desktop.csproj'
# Keep the SDK-patch-specific ILLink analyzer out of this untrimmed, locked packaging restore.
& dotnet publish $project -c Release "-p:SyncSharkZigPath=$env:ZIG_EXE" "-p:SyncSharkExplorerBinary=$([IO.Path]::GetFullPath((Join-Path $BuildRoot 'desktop-build/native/SyncShark.Explorer.dll')))" -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableSingleFileAnalyzer=false -p:IncludeNativeLibrariesForSelfExtract=true -p:RestoreLockedMode=true "-p:Version=$Version" "-p:SyncSharkSourceRevision=$SourceCommit" --artifacts-path (Join-Path $BuildRoot 'desktop-build') -o $OutputDirectory | Out-Host
if ($LASTEXITCODE) { throw "Desktop publish failed: $LASTEXITCODE" }

# The protected package activates the same external Desktop that setup and Start use.
Import-Module (Join-Path $PSScriptRoot 'SyncShark.Release.psm1') -Force
$names = Get-SyncSharkInstallerNames $OutputDirectory
$native = Join-Path $BuildRoot 'desktop-build/native'
Add-Type -Path (Join-Path $Repository 'ExplorerMenu/SyncShark.IdentityPackage.cs')
$text = Get-Content -Raw -LiteralPath (Join-Path $Repository 'apps/SyncShark.Desktop/Text/desktop-strings.json') | ConvertFrom-Json
$relative = Join-Path $names.ProductFolder 'app' $names.DesktopExecutable
[IO.File]::WriteAllLines((Join-Path $native 'ExplorerTarget.g.h'), @(
    "#define EXPLORER_DESKTOP L$(ConvertTo-Json $relative -Compress)",
    "#define EXPLORER_OPEN_FAILED L$(ConvertTo-Json $text.ExplorerOpenFailed -Compress)",
    "#define EXPLORER_TITLE L$(ConvertTo-Json $text.AppName -Compress)"))
& $env:ZIG_EXE cc -target x86_64-windows-gnu -O2 -s -municode '-Wl,--subsystem,windows' "-I$native" -o (Join-Path $native ([SyncSharkIdentityPackage]::LauncherName)) (Join-Path $Repository 'ExplorerMenu/ExplorerTarget.c') -luser32 -lshell32 -lole32 -luuid -lapi-ms-win-core-path-l1-1-0
if ($LASTEXITCODE) { throw "Explorer activation target build failed: $LASTEXITCODE" }
