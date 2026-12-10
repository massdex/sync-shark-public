# Requires Windows PowerShell 5.1. Raw fixtures use the same lock filename as the packaged scripts.
$fixtureRepository = Split-Path $PSScriptRoot
. (Join-Path $fixtureRepository 'Installer/setup.ps1') -FunctionsOnly
$resourceNames = [IO.File]::ReadAllText((Join-Path $fixtureRepository 'core/SyncShark.Core/Contracts/ResourceNames.cs'))
if ($resourceNames -cnotmatch 'public const string SetupLockFile = "([^"]+)";') { throw 'Cannot resolve the package lock filename.' }
$script:SetupLockFile = $Matches[1]
