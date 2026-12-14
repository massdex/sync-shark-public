param([string]$Root)
$ErrorActionPreference = 'Stop'
$repository = Split-Path $PSScriptRoot
if (-not $Root) { $Root = Join-Path ([IO.Path]::GetTempPath()) ('setup-mutants-' + [guid]::NewGuid().ToString('N')) }
$mutants = @(
    @('downgrade', 'setup.ps1', 'Assert-SetupUpgrade $version $installedVersion', '$null = $version', 'Direct downgrade was accepted.'),
    @('payload-proof', 'setup.ps1', 'if ($item.Identity -cne $entry.Identity -or (-not $entry.Directory -and $item.Hash() -cne $entry.Hash)) {', 'if ($false) {', 'Changed payload was admitted for publication.'),
    @('owned-members', 'setup.ps1', 'Remove-SetupPredecessor $retired.Path }', '[IO.Directory]::Delete($retired.Path,$true) }', 'Upgrade lost a file setup never installed.'),
    @('uninstaller-unproved', 'setup.ps1', 'if ($source -and -not $unproved -and', 'if ($source -and', 'Upgrade deleted the uninstaller of an unproved predecessor.'),
    @('missing-member', 'setup.ps1', '{ $unproved = $true; continue }', '{ continue }', 'Upgrade deleted the uninstaller despite a missing listed file.'),
    @('best-effort-cleanup', 'setup.ps1', ("`n" + '    } catch { Write-Warning $_.Exception.Message }'), ("`n" + '    } catch { throw }'), 'Cleanup failure stopped registration or restart.'),
    @('changed-member', 'setup.ps1', 'if ($file.Hash() -ceq $member.Hash) {', 'if ($true) {', 'Upgrade deleted a changed predecessor member.'),
    @('publication-proof', 'setup.ps1', 'if ($member.Hash() -cne $entry.Hash)', 'if ($false)', 'Changed payload was published.'),
    @('invoker', 'setup.manifest', 'asInvoker', 'requireAdministrator', 'Setup elevation contract changed.'),
    @('process-policy', 'SyncSharkSetup.cs', 'ExecutionPolicySwitch, "Bypass"', 'ExecutionPolicySwitch, "RemoteSigned"', 'Setup lost process-scoped policy.'),
    @('ancestor-hold', 'SetupFileSystem.cs', 'uint access = ReadAttributes | GenericRead;', 'uint access = ReadAttributes | GenericRead; if (isDirectory && !mutable && !junction) access = ReadAttributes;', 'Held ancestry allowed a directory replacement.'),
    @('rename-termination', 'SetupFileSystem.cs', '            Marshal.WriteInt16(buffer, nameOffset + name.Length, 0);', '', 'Native rename did not publish the exact target name.'),
    @('rename-parent-sharing', 'SetupFileSystem.cs', 'uint share = isDirectory && !junction ? 3U : 1U;', 'uint share = 1U;', 'Held-parent cross-directory rename failed with 0x80070020.'),
    @('post-rename-conversion', 'SetupFileSystem.cs', '            Verify();', '', 'Post-rename conversion was not refused.'),
    @('held-directory-conversion', 'SetupFileSystem.cs', 'public void Verify() { Information(handle, Path, isDirectory, junction); }', 'public void Verify() { }', 'Held empty directory conversion was not refused.'),
    @('no-follow', 'SetupFileSystem.cs', '((result.Attributes & ReparsePointAttribute) != 0) != junction ||', '', 'Payload inventory followed a junction.'),
    @('hardlink', 'SetupFileSystem.cs', '(!isDirectory && result.Links != 1) ||', '', 'A hardlinked setup claim was accepted.'),
    @('exclusive-claim', 'SetupFileSystem.cs', 'claim ? 0U : share', 'claim ? 7U : share', 'Concurrent setup claim was accepted.')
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
    foreach ($name in @('setup.ps1','SetupFileSystem.cs','SetupMessages.cs','setup-strings.xml','setup.manifest','SyncSharkSetup.cs')) {
        Copy-Item -LiteralPath (Join-Path $repository ('Installer/' + $name)) -Destination $installer
    }
    $fixture = Join-Path $tools 'Test-SyncSharkSetup.ps1'
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Test-SyncSharkSetup.ps1') -Destination $fixture
    Copy-Item (Join-Path $PSScriptRoot 'Test-SyncSharkSetupUpgrade.ps1') $tools
    Copy-Item (Join-Path $PSScriptRoot 'Test-SyncSharkSetupClaim.ps1') $tools
    Copy-Item (Join-Path $PSScriptRoot 'Import-SyncSharkSetupFixture.ps1') $tools
    $contracts = [IO.Directory]::CreateDirectory((Join-Path $case 'core/SyncShark.Core/Contracts'))
    Copy-Item (Join-Path $repository 'core/SyncShark.Core/Contracts/ResourceNames.cs') $contracts.FullName
    Copy-Item (Join-Path $PSScriptRoot 'SyncShark.Registration.psm1') $tools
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
