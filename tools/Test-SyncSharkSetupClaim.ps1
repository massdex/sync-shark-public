# Requires Windows PowerShell 5.1. Exercise both dialog choices without showing UI.
param([Parameter(Mandatory)][string]$Root)
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot) 'Installer/setup.ps1') -FunctionsOnly
$path = Join-Path $Root ([guid]::NewGuid().ToString('N'))
$holder = [SetupFileSystem]::OpenSetupClaim($path)
try {
    $script:choices = 0
    function Confirm-SetupClaimRetry { $script:choices++; return $false }
    try { $other = Open-SetupInstallClaim $path; $other.Dispose(); throw 'A competing installer was admitted.' }
    catch { if ($_.Exception.GetBaseException().NativeErrorCode -ne 32) { throw } }
    if ($script:choices -ne 1) { throw 'Cancel did not stop after the first choice.' }

    $script:choices = 0
    function Confirm-SetupClaimRetry {
        $script:choices++
        if ($script:choices -eq 2) { $holder.Dispose() }
        return $true
    }
    $claim = Open-SetupInstallClaim $path
    $claim.Dispose()
    if ($script:choices -ne 2) { throw 'Setup did not retry once for each choice.' }
} finally { $holder.Dispose() }
'PASS Cancel preserves the sharing violation; Retry attempts the claim again.'
