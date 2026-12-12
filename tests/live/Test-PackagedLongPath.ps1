# Requires: Windows, PowerShell 5.1+, Windows SDK manifest tool, published package and built Core.Tests.
param([Parameter(Mandatory)][string]$Package, [Parameter(Mandatory)][string]$Checks, [Parameter(Mandatory)][string]$Scratch, [Parameter(Mandatory)][string]$ManifestTool)
$ErrorActionPreference = 'Stop'
$probe = New-Item -ItemType Directory -Path (Join-Path $Scratch ([guid]::NewGuid()))
try {
    # A single-file host always runs its bundled Main. Run the check under its actual PE manifest instead.
    $hostExe = (Get-Item -LiteralPath (Join-Path $Package 'Sync Shark.exe')).FullName
    Get-ChildItem -LiteralPath $Checks | Copy-Item -Destination $probe.FullName -Recurse
    $runner = Join-Path $probe.FullName 'SyncShark.Core.Tests.exe'
    & $ManifestTool -nologo "-inputresource:$hostExe;#1" "-outputresource:$runner;#1"
    if ($LASTEXITCODE) { throw 'Cannot apply the packaged host manifest to the check runner.' }
    $root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
    & $runner $root (Join-Path $root 'core/CLI-CAPABILITIES.md') --strict --check LongPathReplacement
    if ($LASTEXITCODE) { throw "Packaged long-path check failed: $LASTEXITCODE" }
} finally { Remove-Item -LiteralPath $probe.FullName -Recurse -Force }
