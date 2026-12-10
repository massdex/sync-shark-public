#requires -Version 7.0
# Requires: Windows, PowerShell 7, git, the .NET SDK and workloads pinned by global.json and the solution, Zig at ZIG_EXE.
# The full solution owns every production and test project build.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$SourceRevision, [string]$DocReports)
$ErrorActionPreference = 'Stop'
$solution = Join-Path $PSScriptRoot '../../SyncShark.sln'
& dotnet restore $solution --locked-mode
if ($LASTEXITCODE) { exit $LASTEXITCODE }
# Locked mode writes a missing lock file instead of failing, so a restore must leave every lock file as committed.
$written = @(& git -C (Split-Path $solution) status --porcelain --untracked-files=all -- '*packages.lock.json')
if ($LASTEXITCODE) { exit $LASTEXITCODE }
if ($written) {
    foreach ($line in $written) { Write-Host $line; Get-Content -LiteralPath (Join-Path (Split-Path $solution) $line.Substring(3)) | Write-Host }
    throw 'Restore wrote lock files; commit the files shown above.'
}
$capture = if ($DocReports) { @('--no-incremental', "-p:DocReports=$DocReports") } else { @() }
& dotnet build $solution @capture -c Release --no-restore "-p:SyncSharkZigPath=$env:ZIG_EXE" "-p:SyncSharkSourceRevision=$SourceRevision" --nologo
if ($LASTEXITCODE -or !$DocReports) { exit $LASTEXITCODE }
# The solution does not compile the instrumentation sources under tests/. Keep its restore and intermediates separate.
$android = Join-Path $PSScriptRoot '../../apps/SyncShark.Android/SyncShark.Android.csproj'
& dotnet build $android -c Release -t:Compile --artifacts-path "$DocReports/android-build" -p:RestoreLockedMode=true -p:SyncSharkInstrumented=true "-p:SyncSharkSourceRevision=$SourceRevision" "-p:DocReports=$DocReports/instrumented" --nologo
exit $LASTEXITCODE
