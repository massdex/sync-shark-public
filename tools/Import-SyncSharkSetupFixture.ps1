# Requires Windows PowerShell 5.1. Raw fixtures use the same file and folder names as the packaged scripts.
$fixtureRepository = Split-Path $PSScriptRoot
. (Join-Path $fixtureRepository 'Installer/setup.ps1') -FunctionsOnly
$resourceNames = [IO.File]::ReadAllText((Join-Path $fixtureRepository 'core/SyncShark.Core/Contracts/ResourceNames.cs'))
if ($resourceNames -cnotmatch 'public const string SetupLockFile = "([^"]+)";') { throw 'Cannot resolve the package lock filename.' }
$script:SetupLockFile = $Matches[1]
$installerNames = [IO.File]::ReadAllText((Join-Path $fixtureRepository 'core/SyncShark.Cli/Shared/InstallerNames.cs'))
foreach ($name in 'ProgramFolder', 'StagingFolder', 'RestartFile') {
    if ($installerNames -cnotmatch "public const string $name = `"([^`"]+)`";") { throw "Cannot resolve the package name: $name" }
    Set-Variable -Name "Setup$name" -Value $Matches[1] -Scope Script
}

$script:SetupEngine = 'engine'
# Disposable first-instance endpoint; never contend with a real installed host.
$script:FixturePipe = 'SetupFixture.' + [guid]::NewGuid().ToString('N')
function Open-SetupHostReservation { return [HostPipeAdmission]::Listen($script:FixturePipe,$true) }
