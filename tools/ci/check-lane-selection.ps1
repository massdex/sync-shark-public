#requires -Version 7.0
# Requires: PowerShell 7 on any OS; reads repository files only.
# The hosted lane runs the entire offline registry.
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$workflow = Get-Content -Raw -LiteralPath (Join-Path $root '.github/workflows/sync-shark-ci.yml')
$coreRunner = Get-Content -Raw -LiteralPath (Join-Path $root 'core/SyncShark.Core.Tests/Program.cs')
if ($workflow -notmatch 'SyncShark\.Core\.Tests\.exe \$env:GITHUB_WORKSPACE \$inventory' -or $coreRunner -notmatch 'CheckRegistry\.All\(') { throw 'Hosted CI must invoke every registered core check.' }
