# Requires Windows, PowerShell 7.6 or later, git, the .NET 10 SDK, and Zig at ZIG_EXE.
#Requires -Version 7.6
param([Parameter(Mandatory)][string]$Repository, [Parameter(Mandatory)][string]$BuildRoot,
      [Parameter(Mandatory)][string]$OutputDirectory, [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$SourceCommit,
      [ValidateSet('x64','arm64')][string]$Architecture='x64', [string]$LayoutBuildRoot=$BuildRoot, [string]$Version)
$ErrorActionPreference = 'Stop'
$versionProperty = @(if ($Version) { "-p:Version=$Version" })
Import-Module (Join-Path $PSScriptRoot 'SyncShark.Release.psm1') -Force
$explorerDll = [IO.Path]::GetFullPath((Get-SyncSharkExplorerDll $Repository $BuildRoot))
$mountProject = 'core/SyncShark.DriveMount/SyncShark.DriveMount.csproj'
function Publish-Project([string]$Project, [string]$Destination) {
    $framework = if ($Project.StartsWith('apps/')) { 'net10.0-windows10.0.19041.0' } else { 'net10.0-windows' }
    & dotnet publish (Join-Path $Repository $Project) -c Release -f $framework "-p:SyncSharkZigPath=$env:ZIG_EXE" "-p:SyncSharkExplorerBinary=$explorerDll" "-p:RuntimeIdentifier=win-$Architecture" --self-contained true -p:PublishSingleFile=true -p:DebugType=none -p:EnableSingleFileAnalyzer=false -p:IncludeNativeLibrariesForSelfExtract=true -p:RestoreLockedMode=true @versionProperty "-p:SyncSharkSourceRevision=$SourceCommit" --artifacts-path (Join-Path $BuildRoot 'desktop-build') -o $Destination | Out-Host
    if ($LASTEXITCODE) { throw "Publish failed for ${Project}: $LASTEXITCODE" }
}
# Host, CLI, Desktop and drive mount use the same single-file packaging and locked restore.
foreach ($project in 'core/SyncShark.Host/SyncShark.Host.csproj', 'core/SyncShark.Cli/SyncShark.Cli.csproj', 'apps/SyncShark.Desktop/SyncShark.Desktop.csproj') { Publish-Project $project $OutputDirectory }
# The product layout is read from the built CLI.
$names = Get-SyncSharkInstallerNames $LayoutBuildRoot
$mountOutput = Join-Path $OutputDirectory $names.DriveFolder
Publish-Project $mountProject $mountOutput

# Archive only the mount process and its exact linked source and build inputs, with the project's relative layout.
[xml]$definition = [IO.File]::ReadAllText((Join-Path $Repository $mountProject))
$mountSource = Split-Path $mountProject
$inputs = @($mountSource.Replace([IO.Path]::DirectorySeparatorChar, '/'), 'Directory.Build.props', 'global.json') + @(foreach ($item in $definition.SelectNodes('//Compile[@Include] | //EmbeddedResource[@Include]')) {
    [IO.Path]::GetRelativePath($Repository, [IO.Path]::GetFullPath((Join-Path $Repository $mountSource $item.Include))).Replace([IO.Path]::DirectorySeparatorChar, '/')
})
& git -C $Repository -c core.autocrlf=input archive --format=zip "--output=$(Join-Path $mountOutput $names.DriveSource)" $SourceCommit -- @inputs
if ($LASTEXITCODE) { throw 'Cannot archive the exact corresponding source.' }
foreach ($notice in 'LICENSE', 'NOTICE') { Copy-Item -LiteralPath (Join-Path $Repository $mountSource $notice) -Destination $mountOutput }

# The protected package activates the same external Desktop that setup and Start use.
$native = Join-Path $BuildRoot 'desktop-build/native'
Add-Type -Path (Join-Path $Repository 'ExplorerMenu/SyncShark.IdentityPackage.cs')
$text = Get-Content -Raw -LiteralPath (Join-Path $Repository 'core/SyncShark.Host/Presentation/client-strings.json') | ConvertFrom-Json
$windows = Get-Content -Raw -LiteralPath (Join-Path $Repository 'core/SyncShark.Host/Presentation/client-strings-windows.json') | ConvertFrom-Json
$relative = Join-Path $names.ProductFolder $names.ProgramFolder $names.DesktopExecutable
[IO.File]::WriteAllLines((Join-Path $native 'ExplorerTarget.g.h'), @(
    "#define EXPLORER_DESKTOP L$(ConvertTo-Json $relative -Compress)",
    "#define EXPLORER_OPEN_FAILED L$(ConvertTo-Json $windows.ExplorerOpenFailed -Compress)",
    "#define EXPLORER_TITLE L$(ConvertTo-Json $text.AppName -Compress)"))
$cpu = & dotnet msbuild (Join-Path $Repository 'apps/SyncShark.Desktop/SyncShark.Desktop.csproj') "-p:RuntimeIdentifier=win-$Architecture" -getProperty:ExplorerCpu
if ($LASTEXITCODE) { throw "Cannot read the Explorer CPU for win-$Architecture." }
& $env:ZIG_EXE cc -target "$cpu-windows-gnu" -O2 -s -municode '-Wl,--subsystem,windows' "-I$native" -o (Join-Path $native ([SyncSharkIdentityPackage]::LauncherName)) (Join-Path $Repository 'ExplorerMenu/ExplorerTarget.c') -luser32 -lshell32 -lole32 -luuid -lapi-ms-win-core-path-l1-1-0
if ($LASTEXITCODE) { throw "Explorer activation target build failed: $LASTEXITCODE" }
