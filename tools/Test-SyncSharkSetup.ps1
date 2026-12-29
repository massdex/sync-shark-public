# Requires Windows PowerShell 5.1, NTFS, the .NET Framework 4.x C# compiler, and what its Shell and Stage checks name.
param([string]$Root, [switch]$RequireNonAdmin, [switch]$Mutant)
$ErrorActionPreference = 'Stop'
$repository = Split-Path $PSScriptRoot
if (-not $Root) { $Root = Join-Path ([IO.Path]::GetTempPath()) ('sync-shark-setup-tests-' + [guid]::NewGuid().ToString('N')) }
[IO.Directory]::CreateDirectory($Root) | Out-Null
if ($RequireNonAdmin) {
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'The required unelevated fixture is running as administrator.' }
}
. (Join-Path $PSScriptRoot 'Import-SyncSharkSetupFixture.ps1')
$script = [IO.File]::ReadAllText((Join-Path $repository 'Installer/setup.ps1')).Replace('../core/SyncShark.Host/HostPipeAdmission.cs', 'HostPipeAdmission.cs')
# Only fixture copies are instrumented; no runtime failure hook ships in setup.
function Invoke-SetupVariant([string]$Source, [string]$Case, [string]$Archive, [string]$Install,
    [string]$NativeSource, [string]$Action = 'Invoke-SetupInstall $Archive $Install', [string]$BackupSource) {
    [IO.Directory]::CreateDirectory($Case) | Out-Null
    Copy-Item -LiteralPath (Join-Path $repository 'core/SyncShark.Host/HostPipeAdmission.cs') -Destination $Case
    foreach ($resource in @('SetupBackup.ps1','SetupApproval.ps1','SyncShark.Registration.psm1','SetupFileSystem.cs','SetupMessages.cs','setup-strings.xml')) {
        Copy-Item -LiteralPath (Join-Path $repository ('Installer/' + $resource)) -Destination $Case
    }
    if ($BackupSource) { [IO.File]::WriteAllText((Join-Path $Case 'SetupBackup.ps1'), $BackupSource) }
    if ($NativeSource) { [IO.File]::WriteAllText((Join-Path $Case 'SetupFileSystem.cs'), $NativeSource) }
    [IO.File]::WriteAllText((Join-Path $Case 'setup.ps1'), $Source)
    $child = Join-Path $Case 'child.ps1'
    [IO.File]::WriteAllText($child, "param(`$Archive,`$Install)`r`ntry { . (Join-Path `$PSScriptRoot 'setup.ps1') -FunctionsOnly; $Action } catch { [Console]::Error.WriteLine(`$_.Exception.Message); exit 1 }")
    $process = Start-Process powershell.exe -ArgumentList @('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File', ('"' + $child + '"'), ('"' + $Archive + '"'), ('"' + $Install + '"')) -PassThru -RedirectStandardOutput (Join-Path $Case 'stdout.log') -RedirectStandardError (Join-Path $Case 'stderr.log')
    # Not Start-Process -Wait, which also waits for a program that setup started. The handle keeps the exit code readable.
    try { $null = $process.Handle; $process.WaitForExit(); return $process.ExitCode } finally { $process.Dispose() }
}
if (-not $Mutant) {
    foreach ($owner in @('Shell','Stage')) { & (Join-Path $PSScriptRoot 'Test-SyncSharkSetupCleanupLaunch.ps1') -OwnershipCheck $owner }
}
$native = [IO.File]::ReadAllText((Join-Path $repository 'Installer/SetupFileSystem.cs'))

$terminationCase = Join-Path $Root 'rename-termination'
[IO.Directory]::CreateDirectory($terminationCase) | Out-Null
$terminationSource = Join-Path $terminationCase 'source'
$terminationTarget = Join-Path $terminationCase 'target'
[IO.File]::WriteAllText($terminationSource, 'rename')
$allocation = '        IntPtr buffer = Marshal.AllocHGlobal(bufferSize);'
# Poison the WCHAR immediately after the name; the real writer must terminate it.
$poisonedRename = $native.Replace($allocation, '        IntPtr buffer = Marshal.AllocHGlobal(bufferSize + sizeof(char)); Marshal.WriteInt16(buffer, nameOffset + name.Length, (short)''X''); Marshal.WriteInt16(buffer, nameOffset + name.Length + sizeof(char), 0);')
if ($poisonedRename -ceq $native) { throw 'Rename termination fixture did not bind.' }
$terminationAction = '$held = [SetupFileSystem]::OpenMutableFile($Archive); try { $held.Rename($Install) } finally { $held.Dispose() }'
$terminationExit = Invoke-SetupVariant $script $terminationCase $terminationSource $terminationTarget $poisonedRename $terminationAction
if ($terminationExit -ne 0 -or -not [IO.File]::Exists($terminationTarget)) { throw 'Native rename did not publish the exact target name.' }
if ([IO.File]::ReadAllText($terminationTarget) -cne 'rename' -or [SetupFileSystem]::Exists($terminationSource)) { throw 'Native rename changed file content or retained the source.' }


$sharingSource = Join-Path $Root 'sharing\source'; $sharingTarget = Join-Path $Root 'sharing\target'
$sharingParents = Open-SetupDirectories $sharingSource -Create
$targetParents = Open-SetupDirectories $sharingTarget -Create
$sharingPath = Join-Path $sharingSource 'journal'
[IO.File]::WriteAllText($sharingPath, 'rename')
$sharingJournal = [SetupFileSystem]::OpenMutableFile($sharingPath)
try {
    try { $sharingJournal.Rename((Join-Path $sharingTarget 'journal')) }
    catch {
        $nativeError = $_.Exception
        while ($nativeError.InnerException) { $nativeError = $nativeError.InnerException }
        if ($nativeError -is [ComponentModel.Win32Exception] -and $nativeError.NativeErrorCode -eq [SetupFileSystem]::SharingViolation) {
            throw "Held-parent cross-directory rename failed with 0x80070020. $_"
        }
        throw
    }
} finally {
    $sharingJournal.Dispose()
    foreach ($item in $sharingParents) { $item.Dispose() }
    foreach ($item in $targetParents) { $item.Dispose() }
}
. (Join-Path $PSScriptRoot 'Test-SyncSharkSetupUpgrade.ps1') -Root $Root
$script = $script.Replace('@PROGRAM@',$script:SetupProgramFolder).Replace('@STAGING@',$script:SetupStagingFolder).Replace('@RESTART@',$script:SetupRestartFile)
$script = $script.Replace('@SETUPLOCK@',$script:SetupLockFile).Replace('@HOST@',$script:SetupHost).Replace('@UNINSTALL@',$script:SetupUninstall)
$protected = Join-Path $Root 'foreign-tree'; [IO.Directory]::CreateDirectory($protected) | Out-Null
[IO.File]::WriteAllText((Join-Path $protected 'owned'), 'before')
$inventory = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$inventory.Add('', ''); $inventory.Add('\owned', (Get-FileHash -LiteralPath (Join-Path $protected 'owned') -Algorithm SHA256).Hash)
$handles = Open-SetupTree $protected $inventory; foreach ($handle in $handles) { $handle.Dispose() }
[IO.File]::WriteAllText((Join-Path $protected 'owned'), 'after')
Refuses { $handles = Open-SetupTree $protected $inventory; foreach ($handle in $handles) { $handle.Dispose() } } 'Changed payload was admitted for publication.'
[IO.File]::WriteAllText((Join-Path $protected 'owned'), 'before')
[IO.File]::WriteAllText((Join-Path $protected 'foreign'), 'keep')
Refuses { $handles = Open-SetupTree $protected $inventory; foreach ($handle in $handles) { $handle.Dispose() } } 'Foreign child was admitted for publication.'
Assert ([IO.File]::ReadAllText((Join-Path $protected 'foreign')) -ceq 'keep') 'Foreign child was changed.'
$outside = Join-Path $Root 'outside'; [IO.Directory]::CreateDirectory($outside) | Out-Null
[IO.File]::WriteAllText((Join-Path $outside 'keep'), 'keep')
$link = Join-Path $protected 'link'; New-Item -ItemType Junction -Path $link -Target $outside | Out-Null
$inventory.Add('\foreign', (Get-FileHash -LiteralPath (Join-Path $protected 'foreign') -Algorithm SHA256).Hash); $inventory.Add('\link', ''); $inventory.Add('\link\keep', (Get-FileHash -LiteralPath (Join-Path $outside 'keep') -Algorithm SHA256).Hash)
Refuses { $handles = Open-SetupTree $protected $inventory; foreach ($handle in $handles) { $handle.Dispose() } } 'Payload inventory followed a junction.'
$inventory.Remove('\link') | Out-Null; $inventory.Remove('\link\keep') | Out-Null; $inventory.Add('\absent', 'hash')
[IO.Directory]::Delete($link)
Refuses { $handles = Open-SetupTree $protected $inventory; foreach ($handle in $handles) { $handle.Dispose() } } 'Missing payload member was admitted.'
New-Item -ItemType Junction -Path $link -Target $outside | Out-Null
Assert ([IO.File]::ReadAllText((Join-Path $outside 'keep')) -ceq 'keep') 'External junction target was changed.'
Refuses { Invoke-SetupInstall $old (Join-Path $link 'child') } 'Setup traversed a linked ancestor.'
Assert (-not (Test-Path -LiteralPath (Join-Path $outside 'child'))) 'Setup created a directory through a linked ancestor.'
$ancestors = Open-SetupDirectories $protected
try { Refuses { [IO.Directory]::Move($protected, ($protected + '-moved')) } 'Held ancestry allowed a directory replacement.' }
finally { foreach ($item in $ancestors) { $item.Dispose() } }
# Convert only a disposable held directory; no production failure hook is used.
$junctionSource = @'
using System;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public static class SetupJunctionFixture {
    // Windows SDK access/share/create/flag/control values for this fixture-only conversion.
    private const uint GenericWrite = 0x40000000, ShareAll = 7, OpenExisting = 3;
    private const uint NoFollowDirectory = 0x02200000, SetReparsePoint = 0x000900A4;
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[] input, int length, IntPtr output, int outputLength, out uint returned, IntPtr overlapped);
    public static byte[] JunctionData(string target)
    {
        target = System.IO.Path.GetFullPath(target);
        byte[] substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
        byte[] print = Encoding.Unicode.GetBytes(target);
        int size = 16 + substitute.Length + 2 + print.Length + 2;
        if (size > (16 * 1024)) throw new PathTooLongException();
        byte[] data = new byte[size];
        Array.Copy(BitConverter.GetBytes(0xA0000003U), 0, data, 0, 4);
        Array.Copy(BitConverter.GetBytes((ushort)(size - 8)), 0, data, 4, 2);
        Array.Copy(BitConverter.GetBytes((ushort)substitute.Length), 0, data, 10, 2);
        Array.Copy(BitConverter.GetBytes((ushort)(substitute.Length + 2)), 0, data, 12, 2);
        Array.Copy(BitConverter.GetBytes((ushort)print.Length), 0, data, 14, 2);
        Array.Copy(substitute, 0, data, 16, substitute.Length);
        Array.Copy(print, 0, data, 18 + substitute.Length, print.Length);
        return data;
    }

    public static void Convert(string path, byte[] data) {
        using (var handle = CreateFile(path, GenericWrite, ShareAll, IntPtr.Zero, OpenExisting, NoFollowDirectory, IntPtr.Zero)) {
            if (handle.IsInvalid) throw new Win32Exception();
            uint returned;
            if (!DeviceIoControl(handle, SetReparsePoint, data, data.Length, IntPtr.Zero, 0, out returned, IntPtr.Zero)) throw new Win32Exception();
        }
    }
}
'@
Add-Type -TypeDefinition $junctionSource
$empty = Join-Path $Root 'held-empty'; [IO.Directory]::CreateDirectory($empty) | Out-Null
$heldEmpty = [SetupFileSystem]::OpenDirectory($empty)
try {
    $heldEmpty.Verify()
    [SetupJunctionFixture]::Convert($empty, [SetupJunctionFixture]::JunctionData($outside))
    Refuses { $heldEmpty.Verify() } 'Held empty directory conversion was not refused.'
    Assert ([IO.File]::ReadAllText((Join-Path $outside 'keep')) -ceq 'keep') 'Held-directory refusal changed the external target.'
} finally { $heldEmpty.Dispose() }
$claimPath = Join-Path $Root 'exclusive-claim'
$claim = [SetupFileSystem]::OpenClaim($claimPath)
try { Refuses { $other = [SetupFileSystem]::OpenClaim($claimPath); $other.Dispose() } 'Concurrent setup claim was accepted.' }
finally { $claim.Dispose() }
& (Join-Path $PSScriptRoot 'Test-SyncSharkSetupClaim.ps1') -Root $Root
$claimLink = Join-Path $Root 'claim-hardlink'
New-Item -ItemType HardLink -Path $claimLink -Target $claimPath | Out-Null
Refuses { $other = [SetupFileSystem]::OpenClaim($claimLink); $other.Dispose() } 'A hardlinked setup claim was accepted.'

$fixtureNative = $native + "`r`n" + $junctionSource.Substring($junctionSource.IndexOf('public static class'))
if (-not $Mutant) {
    # Convert the held candidate after its path check. Only the member proof can save the outside file.
    $opened = '$candidatePath = & $childPath $rootPath $candidate $name'
    $proof = '$null = & $childPath $candidatePath $file $leaf'
    $backupScript = [IO.File]::ReadAllText((Join-Path $repository 'Installer/SetupBackup.ps1'))
    $swap = $backupScript.Replace($opened, $opened + '; [SetupJunctionFixture]::Convert($folder,[SetupJunctionFixture]::JunctionData($Install + "-outside"))')
    $bypass = $swap.Replace($proof,'')
    Assert ($swap -cne $backupScript -and $bypass -cne $swap) 'Backup containment fixture did not bind.'
    $action = @'
$script:SetupEngine = 'engine'
function Open-SetupHostReservation { [HostPipeAdmission]::Listen(('SetupFixture.' + [guid]::NewGuid()),$true) }
$result = @(Invoke-SetupInstall $Archive $Install -Stop {} 3>&1)
if ($result[-1] -ne [version]'1.2.4') { throw 'Missing install result.' }
[IO.File]::WriteAllText(($Install + '.log'),($result -join ' '))
'@
    foreach ($variant in $swap,$bypass) {
        $case = Join-Path $Root ('backup-swap-' + ($variant -ceq $bypass)); $target = Join-Path $case 'app-root'
        $candidate = [IO.Directory]::CreateDirectory((Join-Path $target 'backups/update-1.2.3-20260101T0000000000000Z')).FullName
        [void][IO.Directory]::CreateDirectory((Join-Path $target 'engine'))
        [IO.File]::WriteAllText((Join-Path $target 'engine/core-v1.db'),'keeper')
        $external = [IO.Directory]::CreateDirectory($target + '-outside').FullName
        $member = Join-Path $external 'core-v1.db'; $sibling = $external + '.sibling'
        [IO.File]::WriteAllText($member,'outside'); [IO.File]::WriteAllText($sibling,'sibling')
        Assert ((Invoke-SetupVariant $script $case $new $target $fixtureNative $action $variant) -eq 0) 'Junction swap failed the installation.'
        Assert (([IO.File]::GetAttributes($candidate) -band [IO.FileAttributes]::ReparsePoint) -and [IO.File]::ReadAllText($sibling) -ceq 'sibling') 'Missing swap or changed sibling.'
        $keeper = @(Get-ChildItem -LiteralPath (Join-Path $target 'backups') -Directory -Filter 'update-1.2.4-*')
        Assert ($keeper.Count -eq 1 -and [IO.File]::ReadAllText((Join-Path $keeper[0].FullName 'core-v1.db')) -ceq 'keeper') 'Junction swap lost the keeper.'
        $intact = { Assert ([IO.File]::Exists($member) -and [IO.File]::ReadAllText($member) -ceq 'outside') 'Lost outside backup member.' }
        if ($variant -ceq $bypass) {
            Refuses $intact 'Member proof bypass escaped detection.' 'Lost outside backup member.'
            Assert (-not [SetupFileSystem]::Exists($member)) 'Bypass did not delete the member.'
        } else {
            & $intact
            $reason = [Massdex.SyncShark.SetupMessages]::Text('recovery.changed',[object[]]@((Join-Path $candidate 'core-v1.db')))
            Assert ([IO.File]::ReadAllText($target + '.log').Contains($reason)) 'Missing member containment warning.'
        }
    }
}
$renameCase = Join-Path $Root 'post-rename-conversion'
$renameFrom = Join-Path $renameCase 'before'; $renameTo = Join-Path $renameCase 'after'
[IO.Directory]::CreateDirectory($renameFrom) | Out-Null
[IO.Directory]::CreateDirectory($renameTo + '-outside') | Out-Null
[IO.File]::WriteAllText((Join-Path ($renameTo + '-outside') 'keep'), 'keep')
$convertedRename = $fixtureNative.Replace('            Path = target;', '            Path = target; SetupJunctionFixture.Convert(target, SetupJunctionFixture.JunctionData(target + "-outside"));')
Assert ($convertedRename -cne $fixtureNative) 'Post-rename fixture did not bind.'
$renameAction = '$held = [SetupFileSystem]::OpenMutableDirectory($Archive); try { $held.Rename($Install) } finally { $held.Dispose() }'
$renameExit = Invoke-SetupVariant $script $renameCase $renameFrom $renameTo $convertedRename $renameAction
Assert ($renameExit -ne 0) 'Post-rename conversion was not refused.'
Assert ([IO.File]::ReadAllText((Join-Path $renameCase 'stderr.log')).Contains([Massdex.SyncShark.SetupMessages]::Text('object.invalid', [object[]]@($renameTo)))) 'Post-rename refusal did not name the offending path.'
Assert ((-not [SetupFileSystem]::Exists($renameFrom)) -and [SetupFileSystem]::Exists($renameTo)) 'Post-rename fixture did not complete the real rename.'
Assert ([IO.File]::ReadAllText((Join-Path ($renameTo + '-outside') 'keep')) -ceq 'keep') 'Post-rename refusal changed foreign content.'

# A file changed between the check of the unpacked program and its publication: the predecessor comes back and nothing is lost.
$case = Join-Path $Root 'changed-before-publication'; $target = Join-Path $case 'installation'
Invoke-SetupInstall $old $target
$boundary = 'Move-SetupFolder $Stage $Destination'
foreach ($fault in 'changed','foreign') {
    $write = if ($fault -eq 'changed') { "[IO.File]::WriteAllText((Join-Path `$Stage 'content.txt'),'foreign bytes')" } else { "[IO.File]::WriteAllText((Join-Path `$Stage 'foreign'),'foreign bytes')" }
    $variant = $script.Replace($boundary, "$write; $boundary")
    Assert ($variant -cne $script) 'Publication fixture did not bind.'
    $faultCase = Join-Path $case $fault
    Assert ((Invoke-SetupVariant $variant $faultCase $new $target) -ne 0) "Published a program with $fault content."
    Assert ([IO.File]::Exists((Join-Path $target 'app/content.txt')) -and (Active-Version $target) -ceq '1.2.3') "The predecessor did not come back after $fault content."
    $name = if ($fault -eq 'changed') { 'content.txt' } else { 'foreign' }
    $kept = @(Get-ChildItem -LiteralPath (Join-Path $target '.staging') -Recurse -File | Where-Object { [IO.File]::ReadAllText($_.FullName) -ceq 'foreign bytes' -and $_.Name -ceq $name })
    Assert ($kept.Count -eq 1) "Lost $fault content."
    Assert (@(Get-ChildItem -LiteralPath $kept[0].DirectoryName -File -Recurse).Count -eq 1) 'Kept a member that still matched.'
    [IO.File]::Delete($kept[0].FullName); [IO.Directory]::Delete($kept[0].DirectoryName)
}
# A half-copied program, with or without its host, is replaced; bytes setup cannot prove stay in the retired folder.
foreach ($withHost in $false,$true) {
    $retryTarget = Join-Path $case "partial-$withHost"; $partial = Join-Path $retryTarget 'app'
    [void][IO.Directory]::CreateDirectory($partial); [IO.File]::WriteAllText((Join-Path $partial 'content.txt'),'foreign bytes')
    if ($withHost) { [IO.File]::Copy((Join-Path $Root 'payload-1.2.4/Sync Shark.exe'),(Join-Path $partial $script:SetupHost)) }
    Invoke-SetupInstall $new $retryTarget
    Assert ((Active-Version $retryTarget) -ceq '1.2.4') 'Retry did not replace a half-copied program.'
    $retained = @(Get-ChildItem -LiteralPath (Join-Path $retryTarget '.staging') -Directory -Filter '*.retired')
    Assert ($retained.Count -eq 1 -and [IO.File]::ReadAllText((Join-Path $retained[0].FullName 'content.txt')) -ceq 'foreign bytes') 'Retry lost changed predecessor bytes.'
}
# An installed program that cannot be read may be newer, so setup stops instead of replacing it.
$target = Join-Path $case 'unreadable'; Invoke-SetupInstall $new $target
# The read fails once, as when another program lets go of the file a moment later; the folder itself could be replaced.
$readVersion = ${function:Get-SetupVersion}
function Get-SetupVersion([string]$Executable) {
    if ($Executable -like '*\app\*') { throw [ComponentModel.Win32Exception]::new([SetupFileSystem]::SharingViolation) }
    & $readVersion $Executable
}
try { Refuses { Invoke-SetupInstall $old $target } 'An older setup replaced a program it could not read.' } finally { ${function:Get-SetupVersion} = $readVersion }
Assert ((Active-Version $target) -ceq '1.2.4') 'The unreadable program changed.'
# The same for a program that opens but names no version.
$unnamed = Join-Path $target "app/$script:SetupHost"; [IO.File]::WriteAllText($unnamed,'no version')
Refuses { Invoke-SetupInstall $old $target } 'An older setup replaced a program without a readable version.' ([Massdex.SyncShark.SetupMessages]::Text('version.invalid',[object[]]@($unnamed)))
Assert ((Active-Version $target) -ceq '1.2.4' -and [IO.File]::ReadAllText($unnamed) -ceq 'no version') 'The program without a version changed.'

$manifest = [xml][IO.File]::ReadAllText((Join-Path $repository 'Installer/setup.manifest'))
Assert ($manifest.assembly.trustInfo.security.requestedPrivileges.requestedExecutionLevel.level -ceq 'asInvoker') 'Setup elevation contract changed.'
Write-Host "Setup checks passed; unelevated=$RequireNonAdmin; retained synthetic evidence: $Root"
& cmd /c exit 0
