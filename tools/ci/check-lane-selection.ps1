#requires -Version 7.0
# Requires: PowerShell 7 on any OS; reads repository files only.
# The hosted core jobs together run the entire offline registry, and it holds the mandatory checks.
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
. (Join-Path $PSScriptRoot 'MandatoryChecks.ps1')
. (Join-Path $PSScriptRoot 'CheckRegistryIndex.ps1')
$workflow = Get-Content -Raw -LiteralPath (Join-Path $root '.github/workflows/sync-shark-ci.yml')
$coreRunner = Get-Content -Raw -LiteralPath (Join-Path $root 'core/SyncShark.Core.Tests/Program.cs')
Assert-CoreMatrix $workflow
$registered = @((Get-CheckRegistryIndex -Text (Get-Content -Raw -LiteralPath (Join-Path $root 'core/SyncShark.Core.Tests/CheckRegistry.cs'))).Groups.Keys)
foreach ($check in (Get-MandatoryCoreGroups)) { if ($registered -cnotcontains $check) { throw "The mandatory check $check is not registered." } }
if ($coreRunner -notmatch 'CheckRegistry\.All\(') { throw 'Hosted CI must invoke every registered core check.' }
