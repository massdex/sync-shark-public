# Requires Windows PowerShell 5.1 and fsutil. setup.ps1 loads it after SetupMessages; tools/Build-SyncSharkSetup.ps1 also puts it in
# front of SyncShark.Registration.psm1, for the option in Settings.
# The one administrator approval of a first installation: Windows trusts the given certificates, and the change list of the
# drive with the user's profile grows to 1 GB. Refusing it leaves both as they are, and the installation goes on.
$script:SetupJournalBytes = 1GB # A product requirement, not a tuned value.
$script:SetupPromptCancelled = 1223 # winerror.h ERROR_CANCELLED: the user refused the prompt.

# fsutil translates its labels, so the fields are read in their order: USN_JOURNAL_DATA_V0, winioctl.h.
function Get-SetupJournal([string]$Drive) {
    $fields = [regex]::Matches((& (Join-Path ([Environment]::SystemDirectory) 'fsutil.exe') usn queryjournal $Drive | Out-String), '0x[0-9a-fA-F]+')
    if ($LASTEXITCODE -ne 0 -or $fields.Count -lt 7) { return }
    [pscustomobject]@{ MaximumSize = [Convert]::ToUInt64($fields[5].Value, 16); AllocationDelta = [Convert]::ToUInt64($fields[6].Value, 16) }
}

# The elevated program takes its commands from its own command line; no file another program could change is involved.
function Get-SetupApprovalCommand($Certificates, $Journal, [string]$Drive) {
    if ($Certificates.Count) {
        "`$ErrorActionPreference = 'Stop'"
        # Trusted people, the narrowest store that both Windows package installation and file signatures accept.
        "`$store = [Security.Cryptography.X509Certificates.X509Store]::new('TrustedPeople', 'LocalMachine')"
        "`$store.Open('ReadWrite')"
        foreach ($certificate in $Certificates) {
            "`$store.Add([Security.Cryptography.X509Certificates.X509Certificate2]::new([Convert]::FromBase64String('$([Convert]::ToBase64String($certificate.RawData))')))"
        }
    }
    if ($Journal -and $Journal.MaximumSize -lt $script:SetupJournalBytes) {
        "& '$(Join-Path ([Environment]::SystemDirectory) 'fsutil.exe')' usn createjournal m=$script:SetupJournalBytes a=$($Journal.AllocationDelta) $Drive"
        'exit 0' # A change list that cannot grow is skipped silently; only a certificate that failed has ended before this.
    }
}

# The commands that are still missing on this PC, empty when there is nothing to approve.
function Get-SetupMissingApproval($Certificates) {
    $drive = [IO.Path]::GetPathRoot([Environment]::GetFolderPath('UserProfile')).TrimEnd('\')
    @(Get-SetupApprovalCommand $Certificates (Get-SetupJournal $drive) $drive) -join "`n"
}

function Request-SetupApproval($Certificates) {
    $command = Get-SetupMissingApproval $Certificates
    if (-not $command) { return }
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $PSHOME 'powershell.exe'))
    $start.Verb = 'runas'
    $start.WindowStyle = 'Hidden'
    $start.Arguments = '-NoProfile -NonInteractive -EncodedCommand ' + [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    try {
        $process = [Diagnostics.Process]::Start($start)
        try { $process.WaitForExit(); $exit = $process.ExitCode } finally { $process.Dispose() }
        if ($exit -ne 0) { Write-Warning ([Massdex.SyncShark.SetupMessages]::Text('approval.failed', [object[]]@($exit))) }
    } catch [ComponentModel.Win32Exception] {
        if ($_.Exception.GetBaseException().NativeErrorCode -ne $script:SetupPromptCancelled) { Write-Warning $_.Exception.Message }
    }
}
