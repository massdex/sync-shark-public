# Requires: PowerShell 7 on any OS; no external tools or network.
# Offline checks for the route generator's online input boundary.
$ErrorActionPreference = 'Stop'
$generator = Join-Path $PSScriptRoot 'Update-DropboxRoutes.ps1'
$observation = @{}
function Invoke-RestMethod { @{ tree = @(@{ type = 'blob'; path = 'test.stone' }) } }
function Invoke-WebRequest($Headers, $Uri, $OutFile) {
    $observation.stage = Split-Path -Parent $OutFile
    throw 'fixture download failed'
}
try { & $generator -SpecCommit main; throw 'Accepted a moving ref.' }
catch { if ($_.Exception.Message -cne 'An online spec download requires a full Git commit ID.') { throw } }
try { & $generator -SpecCommit ('a' * 40); throw 'Expected the download to fail.' }
catch { if ($_.Exception.Message -cne 'fixture download failed') { throw } }
if (Test-Path -LiteralPath $observation.stage) { throw 'Failed download left its staging directory.' }
