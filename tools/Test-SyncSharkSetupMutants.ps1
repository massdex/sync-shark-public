# Requires Windows PowerShell 5.1, NTFS and the .NET Framework 4.x C# compiler.
# Breaks one rule of setup at a time and expects the named check to fail.
param([string]$Root)
$ErrorActionPreference = 'Stop'
$repository = Split-Path $PSScriptRoot
if (-not $Root) { $Root = Join-Path ([IO.Path]::GetTempPath()) ('setup-mutants-' + [guid]::NewGuid().ToString('N')) }
$mutants = @(
    @('downgrade', 'setup.ps1', 'Assert-SetupUpgrade $Version $installed', '$null = $Version', 'Direct downgrade was accepted.'),
    @('payload-proof', 'setup.ps1', 'if ($file.Hash() -cne $Package[$path])', 'if ($false)', 'Changed payload was admitted for publication.'),
    @('missing-payload', 'setup.ps1', 'if ($held.Count -ne $Package.Count)', 'if ($false)', 'Missing payload member was admitted.'),
    @('failed-stage', 'setup.ps1', 'if ([SetupFileSystem]::Exists($stage)) {', 'if ($false) {', 'A refused or finished setup left its unpacked program behind.'),
    @('unreadable-program', 'setup.ps1', '$installed = Get-SetupVersion $executable', 'try { $installed = Get-SetupVersion $executable } catch { return }', 'An older setup replaced a program it could not read.'),
    @('owned-members', 'setup.ps1', 'Remove-SetupMembers $retired $own.Members $own.Record', '[IO.Directory]::Delete($retired,$true)', 'Upgrade lost a file setup never installed.'),
    @('uninstaller-unproved', 'SyncShark.Registration.psm1', 'if ($Strict -or $files.Count -eq @($Members).Count)', 'if ($true)', 'Upgrade deleted the uninstaller of an unproved predecessor.'),
    @('best-effort-cleanup', 'setup.ps1', ("`n" + '    } catch { Write-Warning $_.Exception.Message }'), ("`n" + '    } catch { throw }'), 'Cleanup failure stopped registration or restart.'),
    @('changed-member', 'SyncShark.Registration.psm1', '$unchanged = $file.Hash() -ceq $Member.Hash', '$unchanged = $true', 'Upgrade deleted a changed predecessor member.'),
    @('restored-predecessor', 'setup.ps1', 'if ($Retired) { Move-SetupFolder $Retired $Destination }', '', 'The predecessor did not come back after changed content.'),
    @('invoker', 'setup.manifest', 'asInvoker', 'requireAdministrator', 'Setup elevation contract changed.'),
    @('ancestor-hold', 'SetupFileSystem.cs', 'uint access = ReadAttributes | GenericRead;', 'uint access = ReadAttributes | GenericRead; if (isDirectory && !mutable) access = ReadAttributes;', 'Held ancestry allowed a directory replacement.'),
    @('rename-termination', 'SetupFileSystem.cs', '            Marshal.WriteInt16(buffer, nameOffset + name.Length, 0);', '', 'Native rename did not publish the exact target name.'),
    @('rename-parent-sharing', 'SetupFileSystem.cs', 'isDirectory ? FileShare.ReadWrite : FileShare.Read', 'FileShare.Read', 'Held-parent cross-directory rename failed with 0x80070020.'),
    @('post-rename-conversion', 'SetupFileSystem.cs', '            Verify();', '', 'Post-rename conversion was not refused.'),
    @('held-directory-conversion', 'SetupFileSystem.cs', 'public void Verify() { Information(handle, Path, isDirectory); }', 'public void Verify() { }', 'Held empty directory conversion was not refused.'),
    @('no-follow', 'SetupFileSystem.cs', '(result.Attributes & ReparsePointAttribute) != 0 ||', '', 'Payload inventory followed a junction.'),
    @('hardlink', 'SetupFileSystem.cs', '(!isDirectory && result.Links != 1) ||', '', 'A hardlinked setup claim was accepted.'),
    @('exclusive-claim', 'SetupFileSystem.cs', 'claim ? FileShare.None', 'claim ? (FileShare)7', 'Concurrent setup claim was accepted.'),
    @('desktop-window', 'setup.ps1', 'Start-Process (Join-Path $folder ''@DESKTOP@'') -WorkingDirectory $folder', 'Start-Process (Join-Path $folder ''@DESKTOP@'') -WorkingDirectory $folder -ArgumentList ''--tray''', "Desktop case window: expected '<>' to run, found '<--tray>'."),
    @('desktop-first', 'setup.ps1', 'if ($existed) { try {', 'if ($true) { try {', "Desktop case first: expected '' to run, found '<>'."),
    @('desktop-nothing', 'setup.ps1', '$existed = [SetupFileSystem]::Exists($folder)', '$existed = @(Get-CimInstance Win32_Process -Filter "Name=''@DESKTOP@''" | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($folder, [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0', "Desktop case nothing: expected '<>' to run, found ''."),
    @('desktop-failed', 'setup.ps1', '            Invoke-SetupInstall $Archive $root $script:RegisterProgram', '            trap { try { Start-Process (Join-Path $folder ''@DESKTOP@'') -WorkingDirectory $folder } catch {}; break }; Invoke-SetupInstall $Archive $root $script:RegisterProgram', "Desktop case failed: expected '' to run, found '<>'."),
    @('desktop-unstartable', 'setup.ps1', 'try { Start-Process (Join-Path $folder ''@DESKTOP@'') -WorkingDirectory $folder } catch { Write-Warning $_.Exception.Message }', 'Start-Process (Join-Path $folder ''@DESKTOP@'') -WorkingDirectory $folder', 'Desktop case unstartable: setup ended with 1.')
)
$failures = [Collections.Generic.List[string]]::new()
foreach ($mutant in $mutants) {
    $case = Join-Path $Root $mutant[0]
    $installer = Join-Path $case 'Installer'
    $tools = Join-Path $case 'tools'
    [IO.Directory]::CreateDirectory($installer) | Out-Null
    [IO.Directory]::CreateDirectory($tools) | Out-Null
    $hostSources = [IO.Directory]::CreateDirectory((Join-Path $case 'core/SyncShark.Host'))
    Copy-Item -LiteralPath (Join-Path $repository 'core/SyncShark.Host/HostPipeAdmission.cs') -Destination $hostSources.FullName
    foreach ($name in @('setup.ps1','SetupBackup.ps1','SetupApproval.ps1','SyncShark.Registration.psm1','SetupFileSystem.cs','SetupMessages.cs','setup-strings.xml','setup.manifest')) {
        Copy-Item -LiteralPath (Join-Path $repository ('Installer/' + $name)) -Destination $installer
    }
    $fixture = Join-Path $tools 'Test-SyncSharkSetup.ps1'
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Test-SyncSharkSetup.ps1') -Destination $fixture
    Copy-Item (Join-Path $PSScriptRoot 'Test-SyncSharkSetupUpgrade.ps1') $tools
    Copy-Item (Join-Path $PSScriptRoot 'Test-SyncSharkSetupClaim.ps1') $tools
    Copy-Item (Join-Path $PSScriptRoot 'Import-SyncSharkSetupFixture.ps1') $tools
    Copy-Item (Join-Path $PSScriptRoot 'SyncShark.Uninstall.ps1') $tools
    $contracts = [IO.Directory]::CreateDirectory((Join-Path $case 'core/SyncShark.Core/Contracts'))
    Copy-Item (Join-Path $repository 'core/SyncShark.Core/Contracts/ResourceNames.cs') $contracts.FullName
    $shared = [IO.Directory]::CreateDirectory((Join-Path $case 'core/SyncShark.Cli/Shared'))
    Copy-Item (Join-Path $repository 'core/SyncShark.Cli/Shared/InstallerNames.cs') $shared.FullName
    $path = Join-Path $installer $mutant[1]
    $source = [IO.File]::ReadAllText($path)
    if ($source.IndexOf($mutant[2], [StringComparison]::Ordinal) -lt 0 -or
        $source.IndexOf($mutant[2], [StringComparison]::Ordinal) -ne $source.LastIndexOf($mutant[2], [StringComparison]::Ordinal)) {
        throw "Mutant did not bind exactly once: $($mutant[0])"
    }
    [IO.File]::WriteAllText($path, $source.Replace($mutant[2], $mutant[3]))
    $output = Join-Path $case 'stdout.log'; $errorLog = Join-Path $case 'stderr.log'
    $process = Start-Process powershell.exe -ArgumentList @('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File', ('"' + $fixture + '"'), '-Mutant', '-Root', ('"' + (Join-Path $case 'evidence') + '"')) -PassThru -Wait -RedirectStandardOutput $output -RedirectStandardError $errorLog
    try {
        $text = [IO.File]::ReadAllText($output) + [IO.File]::ReadAllText($errorLog)
        if ($process.ExitCode -eq 0 -or -not $text.Contains($mutant[4])) {
            $failures.Add($mutant[0])
            Write-Host "Mutant failed to prove its named assertion: $($mutant[0]); exit=$($process.ExitCode); evidence=$case"
            Write-Host $text
        } else { Write-Host "Mutant rejected by named assertion: $($mutant[0]); evidence=$case" }
    } finally { $process.Dispose() }
}
if ($failures.Count) { throw ('Unproved mutants: ' + ($failures -join ', ')) }
& cmd /c exit 0
