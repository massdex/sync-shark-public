# Requires Windows PowerShell 5.1. Exercises setup's dialogs and its administrator approval without showing either.
param([Parameter(Mandatory)][string]$Root)
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot) 'Installer/setup.ps1') -FunctionsOnly
$path = Join-Path $Root ([guid]::NewGuid().ToString('N'))
$holder = [SetupFileSystem]::OpenClaim($path)
try {
    $script:choices = 0
    function Confirm-SetupClaimRetry { $script:choices++; return $false }
    try { $other = Open-SetupInstallClaim $path; $other.Dispose(); throw 'A competing installer was admitted.' }
    catch { if ($_.Exception.GetBaseException().NativeErrorCode -ne [SetupFileSystem]::SharingViolation) { throw } }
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

# Windows refuses to rename a folder while a file below it is open.
$from = [IO.Directory]::CreateDirectory((Join-Path $Root ([guid]::NewGuid().ToString('N')))).FullName
$to = $from + '.moved'
[IO.File]::WriteAllText((Join-Path $from 'content.txt'), 'held')
$holder = [IO.File]::OpenRead((Join-Path $from 'content.txt'))
try {
    $script:choices = 0
    function Confirm-SetupClaimRetry { $script:choices++; return $false }
    $refusal = $null
    try { Move-SetupFolder $from $to } catch { $refusal = $_.Exception.GetBaseException().NativeErrorCode }
    if ($script:choices -ne 1) { throw "Setup asked $script:choices times about a refused move that was cancelled; Windows error $refusal." }
    if ($refusal -ne [SetupFileSystem]::AccessDenied) { throw "Cancel lost the refusal of Windows: $refusal" }
    if ([SetupFileSystem]::Exists($to) -or -not [IO.File]::Exists((Join-Path $from 'content.txt'))) { throw 'Cancel did not leave the folder in its place.' }

    $script:choices = 0
    function Confirm-SetupClaimRetry {
        $script:choices++
        if ($script:choices -eq 2) { $holder.Dispose() }
        return $true
    }
    Move-SetupFolder $from $to
    if ($script:choices -ne 2) { throw "Setup asked $script:choices times about a move that was refused twice." }
    if ([SetupFileSystem]::Exists($from) -or [IO.File]::ReadAllText((Join-Path $to 'content.txt')) -cne 'held') { throw 'Retry did not move the folder.' }
} finally { $holder.Dispose() }
'PASS Cancel leaves a refused folder in its place; Retry moves it.'

# An interactive user reads the error, or the warnings of a finished installation, in a dialog; a clean run shows none.
$script:shown = [Collections.Generic.List[string]]::new()
function Test-SetupInteractive { return $script:interactive }
function Show-SetupMessage([string]$Text, [string]$Buttons, [string]$Icon) { $script:shown.Add("${Icon}: $Text"); return 'OK' }
function Invoke-SetupInstall { & $script:install }
$retained = 'kept folder'; $fault = 'signer fault'
$installed = [Massdex.SyncShark.SetupMessages]::Text('install.success', [object[]]@([version]'1.2.3'))
foreach ($run in @(
    @{ Interactive = $true; Install = { Write-Warning $retained; throw $fault }; Exit = 1; Shown = "Error: $fault`n`n$retained" },
    @{ Interactive = $true; Install = { Write-Warning $retained; [version]'1.2.3' }; Exit = 0; Shown = "Warning: $installed`n`n$retained" },
    @{ Interactive = $true; Install = { [version]'1.2.3' }; Exit = 0; Shown = '' },
    @{ Interactive = $false; Install = { throw $fault }; Exit = 1; Shown = '' })) {
    $script:shown.Clear(); $script:interactive = $run.Interactive; $script:install = $run.Install
    $exit = Invoke-SetupProgram 'payload.zip'
    if ($exit -ne $run.Exit -or ($script:shown -join '|') -cne $run.Shown) { throw "Wrong report of a setup run: exit $exit, $($script:shown -join '|')" }
}
'PASS An interactive run shows its error or its warnings; a clean or silent run shows nothing.'

# The approval trusts exactly the given certificates and only ever enlarges the change list.
$certificate = [pscustomobject]@{ RawData = [byte[]](1, 2, 3) }
$small = [pscustomobject]@{ MaximumSize = 32MB; AllocationDelta = 8MB }; $large = [pscustomobject]@{ MaximumSize = 2GB; AllocationDelta = 8MB }
$both = @(Get-SetupApprovalCommand @($certificate) $small 'X:') -join "`n"
if (-not $both.Contains("'AQID'") -or -not $both.Contains("'TrustedPeople', 'LocalMachine'") -or $both -notmatch "createjournal m=$(1GB) a=$(8MB) X:") { throw 'The approval lacks the certificate or the change list.' }
$errors = $null; $null = [Management.Automation.Language.Parser]::ParseInput($both, [ref]$null, [ref]$errors); if ($errors) { throw "The approved command does not parse: $errors" }
if (Get-SetupApprovalCommand @() $large 'X:') { throw 'Setup would ask for approval although nothing is left to change.' }
if (@(Get-SetupApprovalCommand @() $null 'X:').Count) { throw 'Setup would create a change list on a drive without one.' }
# Run the approved commands without the approval: a change list that cannot grow is no fault, a certificate that failed is one.
$absent = [char[]](90..68) | Where-Object { -not [IO.Directory]::Exists("${_}:\") } | Select-Object -First 1
if (-not $absent) { throw 'The change list check needs a free drive letter.' }
foreach ($run in @(@(), $false), @(@($certificate), $true)) {
    $command = @(Get-SetupApprovalCommand $run[0] $small "${absent}:") -join "`n"
    $process = Start-Process powershell.exe -ArgumentList '-NoProfile','-NonInteractive','-EncodedCommand',([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))) -WindowStyle Hidden -PassThru -Wait
    try { if (($process.ExitCode -ne 0) -ne $run[1]) { throw "Wrong outcome of the approved commands: exit $($process.ExitCode), certificates $($run[0].Count)." } } finally { $process.Dispose() }
}
$journal = Get-SetupJournal ([IO.Path]::GetPathRoot([Environment]::SystemDirectory).TrimEnd('\'))
if ($journal -and ($journal.MaximumSize -le 0 -or $journal.AllocationDelta -le 0 -or $journal.AllocationDelta -gt $journal.MaximumSize)) { throw 'Misread the change list.' }
'PASS The approval changes only what is missing.'

# The option in Settings runs the installed module on its own. Everything that would change Windows is replaced inside it.
$tools = [IO.Directory]::CreateDirectory((Join-Path $Root ('approval-' + [guid]::NewGuid().ToString('N')))).FullName
$installer = Join-Path (Split-Path $PSScriptRoot) 'Installer'
foreach ($name in 'SetupMessages.cs','setup-strings.xml') { Copy-Item -LiteralPath (Join-Path $installer $name) -Destination $tools }
[IO.File]::WriteAllText((Join-Path $tools 'SyncShark.Registration.psm1'), (@('SetupApproval.ps1','SyncShark.Registration.psm1' | ForEach-Object { [IO.File]::ReadAllText((Join-Path $installer $_)) }) -join "`r`n"))
[IO.File]::WriteAllText((Join-Path $tools 'check.ps1'), @'
$ErrorActionPreference = 'Stop'
$module = Import-Module (Join-Path $PSScriptRoot 'SyncShark.Registration.psm1') -PassThru
& $module {
    function script:Get-SyncSharkUntrustedCertificates { if ($script:untrusted) { [pscustomobject]@{ RawData = [byte[]](1, 2, 3) } } }
    function script:Get-SetupJournal { [pscustomobject]@{ MaximumSize = $script:size; AllocationDelta = 8MB } }
    function script:Request-SetupApproval($Certificates) {
        $script:calls += "ask:$(@($Certificates).Count)"
        if ($script:answer -eq 'grant') { $script:untrusted = $false; $script:size = 1GB } elseif ($script:answer -eq 'fail') { Write-Warning 'fault' }
    }
    function script:Get-SyncSharkRegistrationFacts { 'facts' }
    function script:Register-ExplorerPackage($Runtime, $Version, $DesktopExecutable, $Facts) {
        $script:calls += 'menu:' + ((Split-Path -Leaf $Runtime), $Version, $DesktopExecutable, $Facts -join ',')
        'noise'
    }
}
foreach ($run in @(
    @('look', $true, 32MB, 'grant', $false, 'True'), @('look, list only', $false, 32MB, 'grant', $false, 'True'), @('look, nothing', $false, 1GB, 'grant', $false, 'False'),
    @('refused', $true, 32MB, 'refuse', $true, 'ask:1 True'), @('granted', $true, 32MB, 'grant', $true, 'ask:1 menu:@PROGRAM@,@PUBLISHED_VERSION@,@DESKTOP@,facts False'),
    @('list granted', $false, 32MB, 'grant', $true, 'ask:0 False'), @('failed', $true, 32MB, 'fail', $true, 'ask:1 fault'))) {
    & $module { param($untrusted, $size, $answer) $script:untrusted = $untrusted; $script:size = $size; $script:answer = $answer; $script:calls = @() } $run[1] $run[2] $run[3]
    $result = try { Invoke-SyncSharkApproval -Request:$run[4] } catch { $_.Exception.Message }
    $seen = (@(& $module { $script:calls }) + $result) -join ' '
    if ($seen -cne $run[5]) { throw "Wrong approval from Settings, $($run[0]): $seen" }
}
'@)
$process = Start-Process powershell.exe -ArgumentList '-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"' + (Join-Path $tools 'check.ps1') + '"') -WindowStyle Hidden -PassThru -Wait -RedirectStandardError (Join-Path $tools 'stderr.log')
try { if ($process.ExitCode -ne 0) { throw [IO.File]::ReadAllText((Join-Path $tools 'stderr.log')) } } finally { $process.Dispose() }
'PASS Settings asks only on request and registers the Explorer menu only after a granted certificate.'
