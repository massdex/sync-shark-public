param([Parameter(Mandatory)][string]$Root)
$ErrorActionPreference = 'Stop'
$repository = Split-Path $PSScriptRoot
[void][IO.Directory]::CreateDirectory($Root)
. (Join-Path $PSScriptRoot 'Import-SyncSharkSetupFixture.ps1')
$script:SetupHost='Sync Shark.exe'
$script:SetupCli='syncshark.exe'
$script:SetupStatus='status'; $script:SetupHostStart='host start'; $script:SetupHostAbsent='3'
$script:SetupUninstall='tools/SyncShark.Uninstall.ps1'
$script:SetupLayout=[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('["Sync Shark.exe","syncshark.exe","content.txt","tools/SyncShark.Uninstall.ps1"]'))
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
function Assert($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Refuses([scriptblock]$Action, [string]$Message, [string]$Expected) {
    try { & $Action } catch { if ($Expected -and $_.Exception.Message -cne $Expected) { throw }; return }
    throw $Message
}
function Make-Payload([string]$Version) {
    $folder = Join-Path $Root ('payload-' + $Version)
    [IO.Directory]::CreateDirectory($folder) | Out-Null
    $source = Join-Path $Root ($Version + '.cs')
    [IO.File]::WriteAllText($source, @"
using System;
using System.IO;
using System.Reflection;
[assembly:AssemblyFileVersion("$Version.0")]
[assembly:AssemblyInformationalVersion("$Version")]
class Program {
    static int Main(string[] args) {
        string state = Environment.GetEnvironmentVariable("SYNCSHARK_FIXTURE_HOST_STATE");
        switch (String.Join(" ", args)) {
            case "status": return File.Exists(state) && File.ReadAllText(state) != "stopped" ? 0 : 3;
            case "host start": if (File.Exists(state) && File.ReadAllText(state) == "fail-start") return 1; File.WriteAllText(state, "$Version"); return 0;
            case "host stop": File.WriteAllText(state, "stopped"); return 0;
            default: return 2;
        }
    }
}
"@)
    & $compiler /nologo /target:exe "/out:$folder\Sync Shark.exe" $source
    if ($LASTEXITCODE) { throw 'Synthetic payload compilation failed.' }
    Copy-Item -LiteralPath (Join-Path $folder 'Sync Shark.exe') -Destination (Join-Path $folder 'syncshark.exe')
    [IO.File]::WriteAllText((Join-Path $folder 'content.txt'), $Version)
    # The built uninstaller is the predecessor's record of the members it owns.
    $members = @(foreach ($name in 'Sync Shark.exe','syncshark.exe','content.txt') { [ordered]@{Path=$name;Hash=(Get-FileHash -LiteralPath (Join-Path $folder $name) -Algorithm SHA256).Hash} })
    $record = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $members -Compress)))
    [void][IO.Directory]::CreateDirectory((Join-Path $folder 'tools'))
    [IO.File]::WriteAllText((Join-Path $folder $script:SetupUninstall), "`$script:PackageMembers = '$record'")
    $archive = Join-Path $Root ($Version + '.zip')
    Compress-Archive -Path (Join-Path $folder '*') -DestinationPath $archive
    return $archive
}
function Active-Version([string]$Install) {
    return [IO.File]::ReadAllText((Join-Path $Install 'app\content.txt'))
}
$older = Make-Payload '1.2.2'; $old = Make-Payload '1.2.3'; $new = Make-Payload '1.2.4'
$install = Join-Path $Root 'ordinary'
$env:SYNCSHARK_FIXTURE_HOST_STATE = Join-Path $install 'host-state.txt'
Invoke-SetupInstall $old $install
$retainedImage=Join-Path $install 'Drive images/run/image/body/recovered.txt'
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($retainedImage));[IO.File]::WriteAllText($retainedImage,'retained')
Assert ((Active-Version $install) -ceq '1.2.3') 'First install did not publish the launcher.'
# Recreate the previous release's layout with an actual junction and disposable registration.
[void][IO.Directory]::CreateDirectory((Join-Path $install 'versions/.staging'))
[IO.Directory]::Move((Join-Path $install 'app'),(Join-Path $install 'versions/1.2.3'))
New-Item -ItemType Junction -Path (Join-Path $install 'active') -Target (Join-Path $install 'versions/1.2.3') | Out-Null
[void][IO.Directory]::CreateDirectory((Join-Path $install 'versions/1.0.0'))
$state = Join-Path $install 'host-state.txt'
[IO.File]::WriteAllText($state, '1.2.3')
$registration = Import-Module (Join-Path $PSScriptRoot 'SyncShark.Registration.psm1') -PassThru -Force
$run = [pscustomobject]@{'Sync Shark'=('"' + (Join-Path $install 'active/Sync Shark.exe') + '" --notify-ready')}
Invoke-SetupInstall $new $install -Register {
    param($version,$previous)
    & $registration {
        param($root,$previous,$run)
        function Get-ItemProperty { param($LiteralPath,$ErrorAction) $run }
        function Set-ItemProperty { param($LiteralPath,$Name,$Value) $run.$Name=$Value }
        Update-SyncSharkStartup (Join-Path $root 'active') $previous (Join-Path $root 'app') 'Sync Shark.exe' 'Sync Shark Desktop.exe'
    } $install $previous $run
    Assert ([IO.File]::ReadAllText($state) -ceq 'stopped') 'Host restarted before registration.'
} -Stop {
    param($candidate,$obsolete)
    Assert ([IO.File]::ReadAllText((Join-Path $install 'active/content.txt')) -ceq '1.2.3' -and $obsolete.Count -eq 2) 'Stop must see both predecessors before switching.'
    & (Join-Path $candidate $script:SetupCli) host stop
}
Assert ([IO.File]::ReadAllText($retainedImage) -ceq 'retained') 'Upgrade changed user-retained drive image bytes.'
Assert ($run.'Sync Shark' -ceq ('"' + (Join-Path $install 'app/Sync Shark.exe') + '" --notify-ready')) 'Startup no longer points to the installed host.'
Assert ([IO.File]::ReadAllText($state) -ceq '1.2.4') 'Upgrade did not restart the previously running host from the new version.'
Assert (-not (Test-Path (Join-Path $install 'versions')) -and -not (Test-Path (Join-Path $install 'active'))) 'Legacy layout remains after upgrade.'
Assert ((Active-Version $install) -ceq '1.2.4') 'Upgrade did not retarget the launcher.'
Assert (-not ((Get-Item (Join-Path $install 'app')).Attributes -band [IO.FileAttributes]::ReparsePoint)) 'Program directory is not ordinary.'
Refuses { Invoke-SetupInstall $older $install } 'Direct downgrade was accepted.' ([Massdex.SyncShark.SetupMessages]::Text('version.upgrade',[object[]]@()))
Assert ((Active-Version $install) -ceq '1.2.4') 'Downgrade changed the active launcher.'
Assert (-not (Test-Path -LiteralPath (Join-Path $install 'product-root.txt'))) 'Setup created a data pointer.'
Assert (-not (Test-Path -LiteralPath (Join-Path $install 'engine'))) 'Setup created product data.'

$preparation = Join-Path $install ('.staging/' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($preparation) | Out-Null
[IO.File]::WriteAllText((Join-Path $preparation 'partial'), 'incomplete extraction')
$foreignJournal = $preparation + '.journal'
[IO.File]::WriteAllText($foreignJournal, 'keep')
$foreignActive = $preparation + '.active'
New-Item -ItemType Junction -Path $foreignActive -Target $preparation | Out-Null
[IO.File]::WriteAllText($state, 'stopped')
[IO.File]::WriteAllText((Join-Path $install 'app/old-only.txt'), 'user file')
[IO.File]::WriteAllText((Join-Path $install 'app/content.txt'), 'edited')
Invoke-SetupInstall (Make-Payload '1.2.5') $install -Stop {}
$retained = @(Get-ChildItem -LiteralPath (Join-Path $install '.staging') -Filter '*.retired')
Assert ($retained.Count -eq 1 -and [IO.File]::ReadAllText((Join-Path $retained[0].FullName 'old-only.txt')) -ceq 'user file') 'Upgrade lost a file setup never installed.'
$edited = Join-Path $retained[0].FullName 'content.txt'
Assert ((Test-Path -LiteralPath $edited) -and [IO.File]::ReadAllText($edited) -ceq 'edited') 'Upgrade deleted a changed predecessor member.'
Assert (-not (Test-Path -LiteralPath (Join-Path $retained[0].FullName 'Sync Shark.exe')) -and -not (Test-Path -LiteralPath (Join-Path $retained[0].FullName 'syncshark.exe'))) 'Unchanged predecessor members were retained.'
Assert (Test-Path -LiteralPath (Join-Path $retained[0].FullName $script:SetupUninstall)) 'Upgrade deleted the uninstaller of an unproved predecessor.'
Assert ([IO.File]::ReadAllText($state) -ceq 'stopped') 'Upgrade started a previously stopped host.'
Assert ([IO.File]::ReadAllText($foreignJournal) -ceq 'keep') 'Name-only cleanup changed an unproven journal.'
Assert ([SetupFileSystem]::Exists($foreignActive)) 'Name-only cleanup removed an unproven junction.'
Assert ([IO.File]::ReadAllText((Join-Path $preparation 'partial')) -ceq 'incomplete extraction') 'Name-only cleanup changed an unproven preparation.'

# Stop a running predecessor, fail registration after publication, then retry the same package.
[IO.File]::WriteAllText($state,'running')
$retry = Make-Payload '1.2.6'
Refuses { Invoke-SetupInstall $retry $install -Stop { param($candidate) & (Join-Path $candidate $script:SetupCli) host stop } -Register { throw 'interrupted registration' } } 'Registration interruption was ignored.' 'interrupted registration'
Assert ([IO.File]::ReadAllText($state) -ceq 'stopped') 'Fixture did not interrupt a stopped upgrade.'
# The retry's stage is unused; a file added to it after its check is not package content and stays.
$checkPayload = ${function:Assert-SetupPayload}
function Assert-SetupPayload($Tree, [string]$Archive) {
    & $checkPayload $Tree $Archive
    foreach ($stage in [IO.Directory]::GetDirectories((Join-Path $install '.staging'), '????????????????????????????????')) {
        $foreign = Join-Path $stage 'foreign.txt'
        $content = Join-Path $stage 'content.txt'
        if ([IO.File]::Exists($content) -and [IO.File]::ReadAllText($content) -ceq '1.2.6' -and -not [IO.File]::Exists($foreign)) {
            [IO.File]::WriteAllText($foreign, 'not package content')
            # A list rewritten after the check is not trusted, even when it names the added file with its true hash.
            $hash = (Get-FileHash -LiteralPath $foreign -Algorithm SHA256).Hash
            $list = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject @(@{ Path = 'foreign.txt'; Hash = $hash }) -Compress)))
            [IO.File]::WriteAllText((Join-Path $stage $script:SetupUninstall), "`$script:PackageMembers = '$list'")
        }
    }
}
Invoke-SetupInstall $retry $install
${function:Assert-SetupPayload} = $checkPayload
Assert ([IO.File]::ReadAllText($state) -ceq '1.2.6' -and -not (Test-Path (Join-Path $install 'setup.restart'))) 'Retry did not consume the restart intent.'
$foreign = @(Get-ChildItem -LiteralPath (Join-Path $install '.staging') -Recurse -Filter foreign.txt)
Assert ($foreign.Count -eq 1 -and [IO.File]::ReadAllText($foreign[0].FullName) -ceq 'not package content') 'Retry cleanup removed a file that is not package content.'
Assert (-not (Test-Path -LiteralPath (Join-Path $foreign[0].DirectoryName 'Sync Shark.exe'))) 'Retry kept the unused stage members.'
Assert (@(Get-ChildItem -LiteralPath (Join-Path $install '.staging') -Filter '*.retired').Count -eq 1) 'A fully proven predecessor folder was retained.'

# An edit to the uninstaller outside its list does not stop removal of a fully proven predecessor.
[IO.File]::AppendAllText((Join-Path $install ('app/' + $script:SetupUninstall)), "`n# edited")
[IO.File]::WriteAllText($state,'stopped')
# A non-empty file at the restart intent's name is not setup's: it neither restarts the host nor is removed.
$unowned = Join-Path $install 'setup.restart'
[IO.File]::WriteAllText($unowned, 'not a restart intent')
Invoke-SetupInstall (Make-Payload '1.2.7') $install -Stop {}
Assert ([IO.File]::ReadAllText($state) -ceq 'stopped' -and [IO.File]::ReadAllText($unowned) -ceq 'not a restart intent') 'Setup consumed a restart intent it did not create.'
Assert (@(Get-ChildItem -LiteralPath (Join-Path $install '.staging') -Filter '*.retired').Count -eq 1) 'A fully proven predecessor folder was retained.'

# With that file in place, setup cannot record a restart, so it leaves a running host running and refuses.
[IO.File]::WriteAllText($state,'running')
$upgrade = Make-Payload '1.2.8'
Refuses { Invoke-SetupInstall $upgrade $install -Stop { param($candidate) & (Join-Path $candidate $script:SetupCli) host stop } } 'Setup stopped a running host without a durable restart intent.' ([Massdex.SyncShark.SetupMessages]::Text('host.marker',[object[]]@($unowned)))
Assert ([IO.File]::ReadAllText($state) -ceq 'running' -and [IO.File]::ReadAllText($unowned) -ceq 'not a restart intent') 'Setup stopped the host or used a restart intent it did not create.'
[IO.File]::Delete($unowned)

# A member that cannot be deleted stays behind; registration and restart still run.
[IO.File]::SetAttributes((Join-Path $install 'app/content.txt'), [IO.FileAttributes]::ReadOnly)
$script:registered = $false
try { Invoke-SetupInstall $upgrade $install -Stop { param($candidate) & (Join-Path $candidate $script:SetupCli) host stop } -Register { $script:registered = $true } } catch { Write-Host "Upgrade failed: $_" }
Assert ($script:registered -and [IO.File]::ReadAllText($state) -ceq '1.2.8') 'Cleanup failure stopped registration or restart.'
Assert (@(Get-ChildItem -LiteralPath (Join-Path $install '.staging') -Recurse -Filter content.txt | Where-Object { [IO.File]::ReadAllText($_.FullName) -ceq '1.2.7' }).Count -eq 1) 'An unremovable member was not retained.'
# A listed file that is already gone is not proven removed: the other members go, the uninstaller stays.
$before = @(Get-ChildItem -LiteralPath (Join-Path $install '.staging') -Filter '*.retired' | ForEach-Object Name)
[IO.File]::Delete((Join-Path $install 'app/syncshark.exe'))
[IO.File]::WriteAllText($state,'stopped')
Invoke-SetupInstall (Make-Payload '1.2.9') $install -Stop {}
$added = @(Get-ChildItem -LiteralPath (Join-Path $install '.staging') -Filter '*.retired' | Where-Object { $before -notcontains $_.Name })
Assert ($added.Count -eq 1 -and (Test-Path -LiteralPath (Join-Path $added[0].FullName $script:SetupUninstall))) 'Upgrade deleted the uninstaller despite a missing listed file.'
Assert (-not (Test-Path -LiteralPath (Join-Path $added[0].FullName 'Sync Shark.exe'))) 'A missing listed file stopped removal of proven members.'
# An empty file with a named stream, even an empty one, is not setup's: a stopped host stays stopped and the stream stays.
[IO.File]::WriteAllText($unowned,''); Set-Content -LiteralPath $unowned -Stream foreign -Value '' -NoNewline
Invoke-SetupInstall (Make-Payload '1.3.0') $install -Stop {}
Assert ([IO.File]::ReadAllText($state) -ceq 'stopped' -and (Get-Item -LiteralPath $unowned -Stream foreign).Length -eq 0) 'Setup consumed an empty file with a named stream.'
# With that file in place, a running host is left running and setup refuses.
[IO.File]::WriteAllText($state,'running')
$streamUpgrade = Make-Payload '1.3.1'
Refuses { Invoke-SetupInstall $streamUpgrade $install -Stop { param($candidate) & (Join-Path $candidate $script:SetupCli) host stop } } 'Setup stopped a running host behind a file with a named stream.' ([Massdex.SyncShark.SetupMessages]::Text('host.marker',[object[]]@($unowned)))
Assert ([IO.File]::ReadAllText($state) -ceq 'running' -and (Get-Item -LiteralPath $unowned -Stream foreign).Length -eq 0) 'Setup stopped the host or used a file with a named stream.'
[IO.File]::Delete($unowned)
# A stream added to setup's own restart intent while setup holds it keeps the file after the restart.
Add-Type -Name Stream -Namespace Fixture -MemberDefinition '[DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] public static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);'
Invoke-SetupInstall $streamUpgrade $install -Stop { param($candidate) & (Join-Path $candidate $script:SetupCli) host stop } -Register {
    # PowerShell's stream writers open the held file itself, so the stream is created directly (GENERIC_WRITE, CREATE_NEW).
    $stream = [Fixture.Stream]::CreateFile($unowned + ':foreign', 0x40000000, 7, [IntPtr]::Zero, 1, 0, [IntPtr]::Zero)
    if ($stream.IsInvalid) { throw (New-Object ComponentModel.Win32Exception) }; $stream.Dispose()
}
Assert ([IO.File]::ReadAllText($state) -ceq '1.3.1' -and (Get-Item -LiteralPath $unowned -Stream foreign).Length -eq 0) 'Setup deleted its restart intent together with a foreign stream.'
[IO.File]::Delete($unowned)
Write-Host 'PASS fixed-folder install, legacy upgrade and startup migration, host restart policy, downgrade refusal and untouched data.'

# Competing implicit or explicit starters must win the same first instance before opening their store.
$probe = Join-Path $Root 'cold-upgrade'; Invoke-SetupInstall $old $probe
$engine = [IO.Directory]::CreateDirectory((Join-Path $probe 'engine')).FullName
foreach ($suffix in '', '-wal','-shm','-journal') { [IO.File]::WriteAllText((Join-Path $engine ('core-v1.db'+$suffix)),('fixture'+$suffix)) }
$competing = Open-SetupHostReservation
try { Refuses { Invoke-SetupInstall $new $probe -Stop {} } 'Competing host allowed a backup.' } finally { $competing.Dispose() }
Assert (-not [IO.Directory]::Exists((Join-Path $probe 'backups'))) 'Contended reservation opened the backup.'
$backups = Join-Path $probe 'backups'
$later = [IO.Directory]::CreateDirectory((Join-Path $backups 'update-9.9.9-99991231T2359590000000Z')).FullName
$sentinel = Join-Path $later 'core-v1.db'; [IO.File]::WriteAllText($sentinel,'old')
$fixtureState = $env:SYNCSHARK_FIXTURE_HOST_STATE; [IO.File]::WriteAllText($fixtureState,'running')
$blocked = [IO.File]::Open((Join-Path $engine 'core-v1.db'),'Open','ReadWrite','None')
try {
    Refuses { Invoke-SetupInstall $new $probe -Stop { param($candidate) & (Join-Path $candidate $script:SetupCli) host stop } } 'Unreadable backup did not refuse replacement.'
    Assert ((Active-Version $probe) -ceq '1.2.3' -and [IO.File]::ReadAllText($fixtureState) -ceq 'stopped' -and [IO.File]::Exists((Join-Path $probe 'setup.restart'))) 'Backup failure lost the predecessor or restart intent.'
} finally { $blocked.Dispose() }
Assert ([IO.File]::ReadAllText($sentinel) -ceq 'old' -and [IO.Directory]::GetDirectories($backups).Count -eq 2) 'Backup failure pruned a backup.'
$installed = Invoke-SetupInstall $new $probe -Stop {} -Register { Refuses { $other=Open-SetupHostReservation; $other.Dispose() } 'Registration lost the reservation.' }
Assert ($installed -is [version] -and $installed -eq [version]'1.2.4' -and [IO.File]::ReadAllText($fixtureState) -ceq '1.2.4') 'Backup cleanup changed the install result or restart.'
Assert (-not [IO.Directory]::Exists($later) -and [IO.Directory]::GetDirectories($backups).Count -eq 1) 'Setup retained the empty attempt or chose by timestamp.'
$copy = @(Get-ChildItem (Join-Path $probe 'backups') -Directory | Where-Object { [IO.File]::Exists((Join-Path $_.FullName 'core-v1.db')) })
Assert ($copy.Count -eq 1) 'Expected one cold backup.'
foreach ($suffix in '', '-wal','-shm','-journal') { Assert ([IO.File]::ReadAllText((Join-Path $copy[0].FullName ('core-v1.db'+$suffix))) -ceq ('fixture'+$suffix)) 'Backup companion changed.' }

if ($Mutant) { return }
# Interrupt each remaining install stage after a verified copy, using only synthetic predecessors.
foreach ($fault in 'publication','registration','restart','legacy') { & {
    $target = Join-Path $Root $fault
    $prior = [IO.Directory]::CreateDirectory((Join-Path $target 'backups/update-1.2.2-20260101T0000000000000Z')).FullName
    $member = Join-Path $prior 'core-v1.db'; [IO.File]::WriteAllText($member,'prior')
    [IO.File]::WriteAllText($fixtureState,'stopped')
    $null = Invoke-SetupInstall $old $target -Stop {}
    Assert ([IO.File]::ReadAllText($member) -ceq 'prior') 'No-store install pruned a backup.'
    [void][IO.Directory]::CreateDirectory((Join-Path $target 'engine'))
    [IO.File]::WriteAllText((Join-Path $target 'engine/core-v1.db'),'attempt')
    $expectedError = $fault; $register = $null
    switch ($fault) {
        'publication' {
            $check = ${function:Assert-SetupChildren}
            function Assert-SetupChildren($Root,$Manifest) {
                if ($Root -eq (Join-Path $target 'app')) { throw 'publication' }
                & $check $Root $Manifest
            }
        }
        'registration' { $register = { throw 'registration' } }
        'restart' {
            [IO.File]::WriteAllText($fixtureState,'fail-start')
            $expectedError = [Massdex.SyncShark.SetupMessages]::Text('host.restart',[object[]]@('1.2.4',1))
        }
        'legacy' {
            [void][IO.Directory]::CreateDirectory((Join-Path $target 'versions'))
            [IO.Directory]::Move((Join-Path $target 'app'),(Join-Path $target 'versions/1.2.3'))
            New-Item -ItemType Junction -Path (Join-Path $target 'active') -Target (Join-Path $target 'versions/1.2.3') | Out-Null
            function Remove-SetupLegacyLayout { throw 'legacy' }
        }
    }
    $output = @(Refuses { Invoke-SetupInstall $new $target -Stop {} -Register $register } "Ignored $fault failure." $expectedError)
    Assert (-not $output.Count) "Reported success after $fault failure."
    if ($fault -eq 'publication') { Assert ((Active-Version $target) -ceq '1.2.3') 'Publication failure did not restore the predecessor.' }
    $attempt = @(Get-ChildItem -LiteralPath (Join-Path $target 'backups') -Directory -Filter 'update-1.2.4-*')
    Assert ($attempt.Count -eq 1 -and [IO.File]::ReadAllText($member) -ceq 'prior' -and [IO.File]::ReadAllText((Join-Path $attempt[0].FullName 'core-v1.db')) -ceq 'attempt') "Lost a backup on $fault failure."
    if ($fault -eq 'registration') {
        $null = Invoke-SetupInstall $new $target -Stop {}
        Assert ([IO.File]::ReadAllText($member) -ceq 'prior' -and [IO.Directory]::GetDirectories((Join-Path $target 'backups')).Count -eq 2 -and [IO.File]::ReadAllText((Join-Path $attempt[0].FullName 'core-v1.db')) -ceq 'attempt') 'Same-version retry changed backups.'
    }
} }

# Reinstall over a leftover store. Only flat, ordinary snapshots may be removed.
$store = Join-Path $Root 'leftover'; $pool = Join-Path $store 'backups'
[void][IO.Directory]::CreateDirectory((Join-Path $store 'engine'))
[IO.File]::WriteAllText((Join-Path $store 'engine/core-v1.db'),'current')
$other = [IO.Directory]::CreateDirectory((Join-Path $Root 'outside-backups')).FullName
$outsideMember = Join-Path $other 'core-v1.db'; [IO.File]::WriteAllText($outsideMember,'outside')
$paths = @{}
foreach ($kind in 'foreign','invalid','unknown','nested','link','junction','locked','readonly','eligible') {
    $name = "update-1.0.$($paths.Count)-20260101T0000000000000Z"
    if ($kind -eq 'foreign') { $name += '.other' }
    if ($kind -eq 'invalid') { $name = $name.Replace('20260101','20260230') }
    $dir = $paths[$kind] = Join-Path $pool $name
    if ($kind -eq 'junction') { New-Item -ItemType Junction -Path $dir -Target $other | Out-Null; continue }
    [void][IO.Directory]::CreateDirectory($dir)
    [IO.File]::WriteAllText((Join-Path $dir 'core-v1.db'),'old')
}
[IO.File]::WriteAllText((Join-Path $pool 'core-v1.db'),'loose')
[IO.File]::WriteAllText((Join-Path $paths.unknown 'notes'),'keep')
[void][IO.Directory]::CreateDirectory((Join-Path $paths.nested 'core-v2.db'))
New-Item -ItemType HardLink -Path (Join-Path $paths.link 'core-v2.db') -Target $outsideMember | Out-Null
[IO.File]::SetAttributes((Join-Path $paths.readonly 'core-v1.db'),'ReadOnly')
$lockedMember = Join-Path $paths.locked 'core-v1.db-wal'; [IO.File]::WriteAllText($lockedMember,'locked')
$lock = [IO.File]::Open($lockedMember,'Open','Read','Read')
try { $result = @(Invoke-SetupInstall $old $store -Stop {} 3>&1) } finally { $lock.Dispose() }
Assert ($result[-1] -eq [version]'1.2.3' -and [IO.File]::ReadAllText($fixtureState) -ceq 'stopped' -and -not [IO.Directory]::Exists($paths.eligible)) 'Cleanup failure blocked reinstall or independent pruning.'
foreach ($kind in 'foreign','invalid','unknown','nested','link','locked','readonly') {
    Assert ([IO.File]::ReadAllText((Join-Path $paths[$kind] 'core-v1.db')) -ceq 'old') "Changed $kind snapshot."
}
foreach ($kind in 'unknown','nested','link','junction','locked','readonly') {
    Assert (@($result | Where-Object { $_ -is [Management.Automation.WarningRecord] -and $_.Message.Contains($paths[$kind]) }).Count -eq 1) "Missing warning for $kind."
}
$sharingError = [ComponentModel.Win32Exception]::new(32).Message # ERROR_SHARING_VIOLATION
Assert ([IO.File]::ReadAllText($lockedMember) -ceq 'locked' -and ($result -join ' ').Contains($sharingError)) 'Locked member or sharing violation reason lost.'
Assert ([IO.File]::ReadAllText((Join-Path $pool 'core-v1.db')) -ceq 'loose' -and [IO.File]::ReadAllText($outsideMember) -ceq 'outside') 'Changed loose or outside file.'
Assert ([IO.File]::ReadAllText((Join-Path $paths.unknown 'notes')) -ceq 'keep' -and [IO.Directory]::Exists((Join-Path $paths.nested 'core-v2.db')) -and [IO.File]::Exists((Join-Path $paths.link 'core-v2.db')) -and ([IO.File]::GetAttributes($paths.junction) -band [IO.FileAttributes]::ReparsePoint)) 'Changed foreign entries.'
$later = @(Invoke-SetupInstall $new $store -Stop {} 3>&1)
Assert (-not [IO.Directory]::Exists($paths.locked)) "Later update did not remove the unlocked backup. Output: $($later -join ' | ')"

# Replace the backup root with a junction between backup and cleanup.
$linked = Join-Path $Root 'linked-root'; $moved = Join-Path $Root 'saved-backups'
[void][IO.Directory]::CreateDirectory((Join-Path $linked 'engine'))
[IO.File]::WriteAllText((Join-Path $linked 'engine/core-v1.db'),'current')
$linkedRoot = Join-Path $linked 'backups'
$prior = [IO.Directory]::CreateDirectory((Join-Path $linkedRoot 'update-1.2.2-20260101T0000000000000Z')).FullName
[IO.File]::WriteAllText((Join-Path $prior 'core-v1.db'),'old')
$result = @(Invoke-SetupInstall $old $linked -Stop {} -Register {
    [IO.Directory]::Move($linkedRoot,$moved)
    New-Item -ItemType Junction -Path $linkedRoot -Target $moved | Out-Null
} 3>&1)
Assert ($result[-1] -eq [version]'1.2.3' -and ($result -join ' ').Contains($linkedRoot) -and [IO.File]::ReadAllText((Join-Path $prior 'core-v1.db')) -ceq 'old' -and [IO.Directory]::GetDirectories($moved).Count -eq 2) 'Setup pruned through a linked backup root.'
