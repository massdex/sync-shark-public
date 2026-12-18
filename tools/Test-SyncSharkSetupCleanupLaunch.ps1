# Requires: Windows, PowerShell 5.1+ (Stage: 7.6+), CIM, .NET Framework 4.x csc and NTFS for the Shell fixture.
# Verify the actual standalone launcher payload, not the retired in-app download helper.
[CmdletBinding(DefaultParameterSetName='Payload')]
param([Parameter(Mandatory,ParameterSetName='Payload')][string]$Setup,
    [Parameter(Mandatory,ParameterSetName='Ownership')][ValidateSet('Shell','Stage')][string]$OwnershipCheck,
    [Parameter(ParameterSetName='Ownership')][string]$Checks)
$ErrorActionPreference = 'Stop'
if ($OwnershipCheck) {
    $installer = Join-Path (Split-Path $PSScriptRoot) 'Installer'
    if ($OwnershipCheck -eq 'Shell') {
        $shell = [IO.File]::ReadAllText((Join-Path $installer 'SyncSharkSetup.cs'))
        if ($shell -match 'Directory\.Delete\s*\([^,]+,\s*true\s*\)') { throw 'Shell cleanup selects unproved children for recursive removal.' }
        # Run the real shell with a harmless embedded setup script. Its marker is not owned by the shell.
        $case = Join-Path ([IO.Path]::GetTempPath()) ('setup-shell-' + [guid]::NewGuid().ToString('N'))
        [void][IO.Directory]::CreateDirectory($case)
        $probe = Join-Path $case 'setup.ps1'; $record = Join-Path $case 'extracted.txt'
        [IO.File]::WriteAllText($probe, @'
param($Payload)
$ErrorActionPreference = 'Stop'
if ([IO.File]::ReadAllText($Payload) -cne 'fixture') { exit 3 }
foreach ($name in 'payload.zip','setup.ps1','HostPipeAdmission.cs','SetupFileSystem.cs','SetupMessages.cs','setup-strings.xml') {
    try { $file = [IO.File]::OpenWrite((Join-Path $PSScriptRoot $name)); $file.Dispose(); exit 4 } catch [IO.IOException] {}
}
try { [IO.File]::Move($Payload,$Payload+'-moved'); exit 7 } catch [IO.IOException] {}
try { [IO.Directory]::Move($PSScriptRoot,$PSScriptRoot+'-moved'); exit 5 } catch [IO.IOException] {}
$repeat = [IO.File]::Exists($env:SETUP_FIXTURE_RECORD)
[IO.File]::WriteAllText($env:SETUP_FIXTURE_RECORD,$PSScriptRoot)
Set-Content -LiteralPath $Payload -Stream foreign -Value 'file stream' -NoNewline
& $env:ComSpec /d /c ('echo directory stream>"' + $PSScriptRoot + ':foreign"')
if ($LASTEXITCODE -ne 0) { exit 6 }
if ($repeat) { exit 0 }
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'foreign.txt'),'preserved')
exit 23
'@)
        $archive = Join-Path $case 'payload.zip'; [IO.File]::WriteAllText($archive,'fixture')
        $exe = Join-Path $case 'setup.exe'; $compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
        $native = switch ((Get-CimInstance Win32_Processor | Select-Object -First 1).Architecture) { 9 { 'x64' }; 12 { 'arm64' }; default { throw 'Unsupported fixture processor.' } }
        $resources = @("/resource:$archive,payload-$native.zip", "/resource:$probe,setup.ps1", "/resource:$(Join-Path $installer '../core/SyncShark.Host/HostPipeAdmission.cs'),HostPipeAdmission.cs")
        foreach ($name in 'SetupFileSystem.cs','SetupMessages.cs','setup-strings.xml') { $resources += ("/resource:" + (Join-Path $installer $name) + ',' + $name) }
        function Build-FixtureShell($source, $resources) {
            & $compiler /nologo /target:exe /reference:System.Xml.dll ("/out:" + $exe) @resources $source (Join-Path $installer 'SetupMessages.cs') (Join-Path $installer 'SetupFileSystem.cs')
            if ($LASTEXITCODE) { throw 'Fixture shell compilation failed.' }
        }
        $source = Join-Path $installer 'SyncSharkSetup.cs'
        Build-FixtureShell $source $resources
        $saved = $env:SETUP_FIXTURE_RECORD
        try {
            $env:SETUP_FIXTURE_RECORD = $record
            foreach ($expectedExit in 23,0) {
                $child = Start-Process $exe -PassThru -Wait
                try { if ($child.ExitCode -ne $expectedExit) { throw "Expected child exit $expectedExit, got $($child.ExitCode)." } } finally { $child.Dispose() }
                $root = [IO.File]::ReadAllText($record)
                $payload = Join-Path $root 'payload.zip'
                if ((Get-Content -LiteralPath $payload -Stream foreign -Raw) -cne 'file stream' -or
                    (& $env:ComSpec /d /c ('more <"' + $root + ':foreign"')) -cne 'directory stream') { throw 'Cleanup lost a named stream.' }
                foreach ($name in 'payload.zip','setup.ps1','HostPipeAdmission.cs','SetupFileSystem.cs','SetupMessages.cs','setup-strings.xml') {
                    if ((Get-Item -LiteralPath (Join-Path $root $name)).Length -ne 0) { throw "Cleanup retained extracted bytes in $name." }
                }
                if ($expectedExit -eq 23 -and [IO.File]::ReadAllText((Join-Path $root 'foreign.txt')) -cne 'preserved') { throw 'Cleanup changed a foreign file.' }
            }
        } finally { $env:SETUP_FIXTURE_RECORD = $saved }
        # Fail after a verified prefix, then after complete extraction but before PowerShell starts.
        $unlaunchable = Join-Path $case 'unlaunchable.cs'
        $variant = $shell.Replace('"powershell.exe"', '"missing-setup-" + Guid.NewGuid().ToString("N") + ".exe"')
        if ($variant -ceq $shell) { throw 'Setup launch fixture did not bind.' }
        [IO.File]::WriteAllText($unlaunchable,$variant)
        foreach ($failure in 'extraction','launch') {
            $scratch = [IO.Directory]::CreateDirectory((Join-Path $case $failure)).FullName
            if ($failure -eq 'extraction') { Build-FixtureShell $source ($resources -notlike '*,HostPipeAdmission.cs') }
            else { Build-FixtureShell $unlaunchable $resources }
            $savedTmp = $env:TMP
            try {
                $env:TMP = $scratch
                $child = Start-Process $exe -PassThru -Wait
                try { if ($child.ExitCode -ne 1) { throw "Expected setup $failure failure." } } finally { $child.Dispose() }
            } finally { $env:TMP = $savedTmp }
            $roots = @([IO.Directory]::GetDirectories($scratch,'SyncShark-Setup-*'))
            if ($roots.Count -ne 1) { throw "Missing setup preparation for $failure." }
            $last = if ($failure -eq 'extraction') { 'setup.ps1' } else { 'setup-strings.xml' }
            foreach ($name in 'payload.zip',$last) {
                if ((Get-Item -LiteralPath (Join-Path $roots[0] $name)).Length -ne 0) { throw "Setup $failure retained verified bytes in $name." }
            }
        }
        $wrong = if ($native -eq 'arm64') { 'x64' } else { 'arm64' }
        $resources[0] = "/resource:$archive,payload-$wrong.zip"
        Build-FixtureShell $source $resources
        $stderr = Join-Path $case 'wrong-arch.stderr'
        $child = Start-Process $exe -PassThru -Wait -RedirectStandardError $stderr
        try {
            $text = ([xml][IO.File]::ReadAllText((Join-Path $installer 'setup-strings.xml'))).SelectSingleNode("/messages/message[@key='shell.architecture']").InnerText -f $wrong,$native
            if ($child.ExitCode -ne 1 -or [IO.File]::ReadAllText($stderr).Trim() -cne $text) { throw 'Wrong-architecture setup was not refused before extraction.' }
        } finally { $child.Dispose() }
    } else {
        . (Join-Path $PSScriptRoot 'Import-SyncSharkSetupFixture.ps1')
        $script:SetupHost = 'Sync Shark.exe'
        $script:SetupLayout = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('["Sync Shark.exe","fixture.txt"]'))
        # Replay verifies the installed payload without retaining a duplicate.
        $case = Join-Path ([IO.Path]::GetTempPath()) ('setup-ownership-' + [guid]::NewGuid().ToString('N'))
        $payload = Join-Path $case 'payload'; $installRoot = Join-Path $case 'installation'
        [IO.Directory]::CreateDirectory($payload) | Out-Null
        $source = Join-Path $case 'fixture.cs'
        [IO.File]::WriteAllText($source, 'using System.Reflection; [assembly:AssemblyInformationalVersion("1.2.3")] class Program { static void Main() {} }')
        $compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
        & $compiler /nologo /target:exe ("/out:" + (Join-Path $payload 'Sync Shark.exe')) $source
        if ($LASTEXITCODE -ne 0) { throw 'Synthetic setup member did not compile.' }
        [IO.File]::WriteAllText((Join-Path $payload 'fixture.txt'),'fixture')
        $archive = Join-Path $case 'fixture.zip'; Compress-Archive -Path (Join-Path $payload '*') -DestinationPath $archive
        Invoke-SetupInstall $archive $installRoot
        Invoke-SetupInstall $archive $installRoot
        $stages = @([IO.Directory]::EnumerateDirectories((Join-Path $installRoot '.staging')))
        if ($stages.Count -or [IO.File]::ReadAllText((Join-Path $installRoot 'app/fixture.txt')) -cne 'fixture') { throw 'Reinstall lost the published package or left a duplicate.' }
        $issues = @()
        # A 0.3.95 predecessor has only the old host name. The candidate must still use its new name.
        try {
            $legacy = Join-Path $case 'legacy'; [void][IO.Directory]::CreateDirectory($legacy)
            Copy-Item (Join-Path $payload 'Sync Shark.exe') (Join-Path $legacy 'SyncShark.exe')
            Assert-SetupUpgrade ([version]'1.2.4') (Get-SetupLegacyVersion $legacy)
            try { Assert-SetupUpgrade ([version]'1.2.2') (Get-SetupLegacyVersion $legacy); throw 'Legacy downgrade accepted.' } catch { if (-not $_.Exception.Message.Contains([Massdex.SyncShark.SetupMessages]::Text('version.upgrade',[object[]]@()))) { throw } }
        } catch { $issues += "Legacy predecessor upgrade: $_" }
        # Invalid or interrupted staging must leave the installed host runnable.
        $candidate = Join-Path $case 'candidate'; [void][IO.Directory]::CreateDirectory($candidate)
        [IO.File]::WriteAllText($source,[IO.File]::ReadAllText($source).Replace('1.2.3','1.2.4'))
        & $compiler /nologo /target:exe ("/out:" + (Join-Path $candidate 'Sync Shark.exe')) $source
        if ($LASTEXITCODE -ne 0) { throw 'Synthetic candidate compilation failed.' }
        [IO.File]::WriteAllText((Join-Path $candidate 'fixture.txt'),'candidate')
        $upgradeZip = Join-Path $case 'candidate.zip'; Compress-Archive -Path (Join-Path $candidate '*') -DestinationPath $upgradeZip
        foreach ($fault in 'extra','missing','interrupted') {
            $trial = Join-Path $case $fault; Invoke-SetupInstall $archive $trial
            function Expand-Archive($LiteralPath,$DestinationPath) {
                if ($fault -eq 'interrupted') {
                    [IO.File]::WriteAllText((Join-Path $DestinationPath 'partial.txt'),'retained'); throw 'Extraction interrupted.'
                }
                Microsoft.PowerShell.Archive\Expand-Archive -LiteralPath $LiteralPath -DestinationPath $DestinationPath
                if ($fault -eq 'extra') { [IO.File]::WriteAllText((Join-Path $DestinationPath 'other.txt'),'unowned') }
                else { [IO.File]::Delete((Join-Path $DestinationPath 'fixture.txt')) }
            }
            $refused=$false
            try { Invoke-SetupInstall $upgradeZip $trial } catch { $refused=$true }
            finally { Remove-Item Function:Expand-Archive }
            if (-not $refused -or [IO.File]::ReadAllText((Join-Path $trial 'app/fixture.txt')) -cne 'fixture') {
                $issues += "Staged $fault did not preserve the predecessor."; continue
            }
            & (Join-Path $trial 'app/Sync Shark.exe'); if ($LASTEXITCODE) { throw 'Predecessor cannot run after refused staging.' }
            if ($fault -eq 'interrupted') {
                Invoke-SetupInstall $upgradeZip $trial
                $partial=@(Get-ChildItem -LiteralPath (Join-Path $trial '.staging') -File -Recurse -Filter partial.txt)
                if ($partial.Count -ne 1 -or [IO.File]::ReadAllText($partial[0].FullName) -cne 'retained' -or [IO.File]::ReadAllText((Join-Path $trial 'app/fixture.txt')) -cne 'candidate') { throw 'Partial preparation was reused or lost.' }
            }
        }
        # Package and uninstall the artifact actually emitted by the house builder. The OS registration is a separate boundary.
        $repository = if ($env:GITHUB_WORKSPACE) { $env:GITHUB_WORKSPACE } else { Split-Path $PSScriptRoot }
        $revision = (& git -C $repository rev-parse HEAD).Trim(); if ($LASTEXITCODE) { throw 'Cannot bind fixture publish to source.' }
        $publish = Join-Path $case 'published'
        & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'Publish-SyncSharkDesktop.ps1') -Repository $repository -BuildRoot $case -OutputDirectory $publish -SourceCommit $revision
        if ($LASTEXITCODE) { throw 'Fixture publish failed.' }
        $names = & pwsh -NoProfile -NonInteractive -Command {
            param($module, $directory, $build)
            $ErrorActionPreference = 'Stop'
            Import-Module $module
            $layout = Get-SyncSharkInstallerNames $build
            $contract = [pscustomobject]@{ hostExecutable=$layout.HostExecutable; cliExecutable=$layout.CliExecutable; signedMembers=[pscustomobject]@{} }
            $members = foreach ($name in $layout.HostExecutable,$layout.CliExecutable,$layout.DesktopExecutable,$layout.DriveMember) {
                $hash = Get-SyncSharkSha256 (Join-Path $directory $name)
                if ($name -ceq $layout.DesktopExecutable) {
                    $legacy = Get-SyncSharkSignedMemberHashes $contract
                    $contract | Add-Member desktopExecutable $name
                    try { $null = Get-SyncSharkSignedMemberHashes $contract; throw 'Missing Desktop pin was admitted.' }
                    catch { if ($_.Exception.Message -cne 'Signed executable roles differ from their pins.') { throw } }
                }
                if ($name -ceq $layout.DriveMember) {
                    $contract | Add-Member driveMember $name
                    try { $null=Get-SyncSharkSignedMemberHashes $contract; throw 'Missing mount executable pin was admitted.' }
                    catch { if ($_.Exception.Message -cne 'Signed executable roles differ from their pins.') { throw } }
                }
                $contract.signedMembers | Add-Member $name $hash
                @{ path=$name; sha256=$hash }
            }
            $current = Get-SyncSharkSignedMemberHashes $contract
            if ($legacy.Count -ne 2 -or $current.Count -ne 4) { throw 'Wrong number of signed executable pins.' }
            foreach ($member in $members) {
                if ($current[$member.path] -cne $member.sha256 -or ($member.path -cnotin @($layout.DesktopExecutable,$layout.DriveMember) -and $legacy[$member.path] -cne $member.sha256)) { throw 'Wrong signed executable hash.' }
            }
            $manifest = Join-Path (Split-Path $directory) 'pins-manifest.json'
            @{members=$members} | ConvertTo-Json | Set-Content -LiteralPath $manifest
            try { Assert-SyncSharkExactPackage $directory $manifest (Get-SyncSharkSha256 $manifest) '' $legacy; throw 'Unpinned Desktop was admitted.' }
            catch { if ($_.Exception.Message -cne 'Every packaged executable requires its exact signed pin.') { throw } }
            $layout | ConvertTo-Json -Compress
        } -Args (Join-Path $PSScriptRoot 'SyncShark.Release.psm1'), $publish, $case
        if ($LASTEXITCODE) { throw 'Cannot read published installer names.' }
        $names = $names | ConvertFrom-Json
        $version = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $publish $names.CliExecutable)).ProductVersion.Split('+')[0]
        $kits = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots').KitsRoot10
        $mt = Get-ChildItem -Path (Join-Path $kits 'bin/*/x64/mt.exe') | Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
        if ($Checks) {
            try { & (Join-Path $repository 'tests/live/Test-PackagedLongPath.ps1') -Package $publish -Checks $Checks -Scratch $case -ManifestTool $mt.FullName }
            catch { Write-Warning "Packaged long-path probe: $_" -WarningVariable +issues }
        }
        & (Join-Path $repository 'ExplorerMenu/Test-SyncSharkIdentityPackage.ps1') -BuildRoot $case -Output (Join-Path $publish 'SyncShark.msix') -Version $version -ManifestTool $mt.FullName
        $source=[IO.Compression.ZipFile]::OpenRead((Join-Path $publish (Join-Path $names.DriveFolder $names.DriveSource)))
        try {
            $project='core/SyncShark.DriveMount/SyncShark.DriveMount.csproj'
            $reader=[IO.StreamReader]::new($source.GetEntry($project).Open());try {[xml]$spec=$reader.ReadToEnd()} finally {$reader.Dispose()}
            $repoPrefix=[IO.Path]::GetFullPath($repository).TrimEnd([IO.Path]::DirectorySeparatorChar)+[IO.Path]::DirectorySeparatorChar
            foreach($input in $spec.SelectNodes('//Compile[@Include] | //EmbeddedResource[@Include]')) {
                $full=[IO.Path]::GetFullPath((Join-Path (Join-Path $repository (Split-Path $project)) $input.Include))
                if(!$full.StartsWith($repoPrefix,[StringComparison]::OrdinalIgnoreCase)){throw "Source outside repository: $full"}
                $member=$full.Substring($repoPrefix.Length).Replace([IO.Path]::DirectorySeparatorChar,'/')
                if(!$source.GetEntry($member)){throw "Missing corresponding source: $member"}
            }
        } finally {$source.Dispose()}
        # Check the SDK runtime configurations embedded by single-file publish for each entry point.
        foreach ($exe in $names.HostExecutable,$names.CliExecutable,$names.DesktopExecutable,$names.DriveMember) {
            $configName = [IO.Path]::ChangeExtension([IO.Path]::GetFileName($exe),'runtimeconfig.json')
            $configs = @(Get-ChildItem -LiteralPath (Join-Path $case 'desktop-build/bin') -Filter $configName -File -Recurse)
            if ($configs.Count -ne 1) { throw "Expected one runtime configuration for $exe." }
            $options = (Get-Content -LiteralPath $configs[0].FullName -Raw | ConvertFrom-Json).runtimeOptions
            $framework = if ($exe -ceq $names.DesktopExecutable) { 'Microsoft.WindowsDesktop.App' } else { 'Microsoft.NETCore.App' }
            if ($options.framework -or $options.frameworks -or $framework -notin $options.includedFrameworks.name) { throw "$exe must bundle $framework without shared framework dependencies." }
        }
        $runtime = @($names.InstalledFiles | Where-Object { !$_.StartsWith('tools/',[StringComparison]::Ordinal) })
        $published = @(Get-ChildItem -LiteralPath $publish -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($publish.Length + 1).Replace('\','/') })
        if (Compare-Object $runtime $published -CaseSensitive) { throw 'Fixture publish differs from InstallerNames.InstalledFiles.' }
        [IO.File]::WriteAllText((Join-Path $publish 'unrelated.txt'),'must not ship')
        $built = Join-Path $case 'built'; & pwsh -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'Build-SyncSharkSetup.ps1') -PublishedApp $publish -BuildRoot $case -OutputDirectory $built
        if ($LASTEXITCODE) { throw 'House builder failed.' }
        $artifacts = @(Get-ChildItem -LiteralPath $built -Filter '*.exe' -File); if ($artifacts.Count -ne 1) { throw 'Expected one setup.' }
        Write-Host "Packaged installer size: $($artifacts[0].Length) bytes (unsigned CI fixture)."
        & (Join-Path $PSScriptRoot 'Test-SyncSharkSetupCleanupLaunch.ps1') -Setup $artifacts[0].FullName
        $shell = Start-Process $artifacts[0].FullName -ArgumentList '--fixture-invalid-argument' -PassThru -Wait -RedirectStandardError (Join-Path $case 'shell.stderr')
        try {
            if ($shell.ExitCode -ne 1) { throw 'Standalone setup shell accepted unknown arguments.' }
            if (-not [IO.File]::ReadAllText((Join-Path $case 'shell.stderr')).Contains([Massdex.SyncShark.SetupMessages]::Text('shell.arguments'))) { throw 'Standalone setup shell lost its embedded message resource.' }
        } finally { $shell.Dispose() }
        $artifact = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($artifacts[0].FullName))
        $resources=Join-Path $case 'resources'; [void][IO.Directory]::CreateDirectory($resources)
        foreach ($name in $artifact.GetManifestResourceNames()) {
            $stream=$artifact.GetManifestResourceStream($name); $dest=[IO.File]::Create((Join-Path $resources $name))
            try { $stream.CopyTo($dest) } finally { $dest.Dispose(); $stream.Dispose() }
        }
        . (Join-Path $resources 'setup.ps1') -FunctionsOnly
        $isolated = Join-Path $case 'installed-package'; $zipPath=Join-Path $resources 'payload-x64.zip'; Invoke-SetupInstall $zipPath $isolated
        if (Test-Path -LiteralPath (Join-Path $isolated 'app/unrelated.txt')) { throw 'Unrelated publish input shipped.' }
        # Replace only the fixture's Desktop with a long-lived console image; never start the product.
        $desktopPath = Join-Path $isolated ('app/' + $names.DesktopExecutable)
        $entry = Join-Path $isolated 'app/tools/SyncShark.Uninstall.ps1'
        . $entry
        $rows = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($script:PackageMembers))
        $oldHash = (Get-FileHash -LiteralPath $desktopPath).Hash
        Copy-Item -LiteralPath (Join-Path $env:SystemRoot 'System32/ping.exe') -Destination $desktopPath -Force
        $rows = $rows.Replace($oldHash,(Get-FileHash -LiteralPath $desktopPath).Hash)
        [IO.File]::WriteAllText($entry,[IO.File]::ReadAllText($entry).Replace($script:PackageMembers,[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($rows))))
        $foreign = Join-Path $case $names.DesktopExecutable; Copy-Item -LiteralPath $desktopPath -Destination $foreign
        $children = @()
        try {
            foreach ($exe in $desktopPath,$foreign) { $children += Start-Process $exe '-t 127.0.0.1' -WindowStyle Hidden -PassThru }
            & (Join-Path $PSScriptRoot 'Test-SyncSharkUninstall.ps1') -Root $isolated -Archive $zipPath -Stop {
                if (-not $children[0].HasExited -or $children[1].HasExited) { throw 'Expected only the installed Desktop to have exited before removal.' }
            }
        } finally { foreach ($child in $children) { if (-not $child.HasExited) { $child.Kill(); $child.WaitForExit() }; $child.Dispose() } }
        foreach ($changedName in $names.CliExecutable,$names.HostExecutable,$names.DesktopExecutable) {
            $changedRoot=Join-Path $case ('changed-' + $changedName); Invoke-SetupInstall $zipPath $changedRoot
            . (Join-Path $changedRoot 'app/tools/SyncShark.Uninstall.ps1')
            $cli=Join-Path $changedRoot ('app/' + $names.CliExecutable); $apphostHash=(Get-FileHash -LiteralPath $cli).Hash
            [IO.File]::AppendAllText((Join-Path (Join-Path $changedRoot 'app') $changedName),'changed')
            if ($changedName -cne $names.CliExecutable -and (Get-FileHash -LiteralPath $cli).Hash -cne $apphostHash) { throw 'Changing a different executable modified the CLI.' }
            $stopCalls=[Collections.Generic.List[string]]::new(); $failure=$null
            try { Remove-SyncSharkPackage $changedRoot { throw 'Unexpected unregister.' } { param($path) $stopCalls.Add($path) } } catch { $failure=$_.Exception.Message }
            if ($stopCalls.Count -or $failure -notlike ([Massdex.SyncShark.SetupMessages]::Text('uninstall.changed',[object[]]@("*\$changedName")))) { $issues += "Stop must reject changed $changedName before calling the CLI." }
            else { Write-Host "PASS changed $changedName rejected before stop callback." }
        }
        # Check sharing at callback time, not just a hash before it; the probe opens without changing bytes.
        $pinnedRoot=Join-Path $case 'pinned-runtime'; Invoke-SetupInstall $zipPath $pinnedRoot
        $zip=[IO.Compression.ZipFile]::OpenRead($zipPath)
        try { $runtimeNames=@($zip.Entries | Where-Object { $_.Name -and $_.FullName -ceq $_.Name } | ForEach-Object Name) } finally { $zip.Dispose() }
        if ($runtimeNames -cnotcontains $names.CliExecutable -or $runtimeNames -cnotcontains $names.HostExecutable) { throw 'Incomplete runtime fixture.' }
        $pinned=[Collections.Generic.List[string]]::new()
        & (Join-Path $PSScriptRoot 'Test-SyncSharkUninstall.ps1') -Root $pinnedRoot -Archive $zipPath -Stop {
            param($verifiedCli)
            foreach ($name in $runtimeNames) {
                $path=Join-Path ([IO.Path]::GetDirectoryName($verifiedCli)) $name
                try { $probe=[IO.File]::Open($path,'Open','Write',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)); $probe.Dispose() }
                catch { if (($_.Exception.GetBaseException().HResult -band 65535) -ne 32) { throw }; $pinned.Add($name) }
            }
        }
        if ($pinned.Count -ne $runtimeNames.Count) { $issues += 'Every declared runtime file must remain read-held during the stop callback.' }
        else { Write-Host "PASS $($pinned.Count) runtime files remained read-held through the stop callback." }
        # An omitted unregister must fail even if the archive and launcher are fully removed.
        $omittedRoot=Join-Path $case 'omitted-unregister'; Invoke-SetupInstall $zipPath $omittedRoot
        $entry=Join-Path $omittedRoot 'app/tools/SyncShark.Uninstall.ps1'; $original=[IO.File]::ReadAllText($entry)
        $mutation=$original.Replace('& $Unregister $version','$null = $version'); if ($mutation -ceq $original) { throw 'Unregister mutation did not bind.' }
        [IO.File]::WriteAllText($entry,$mutation,[Text.UTF8Encoding]::new($false))
        $failure=$null
        try { & (Join-Path $PSScriptRoot 'Test-SyncSharkUninstall.ps1') -Root $omittedRoot -Archive $zipPath } catch { $failure=$_.Exception.Message }
        if ($failure -ne 'Expected exactly one unregister after successful removal.') { $issues += 'Removal oracle failed to reject an omitted unregister.' }
        else { Write-Host 'PASS removal oracle rejected omitted unregister.' }
        # Windows may deny a file disposition after it has opened and hashed successfully.
        $retryRoot=Join-Path $case 'retry-removal'; Invoke-SetupInstall $zipPath $retryRoot
        $retryEntry=Join-Path $retryRoot 'app/tools/SyncShark.Uninstall.ps1'
        $readonly=Join-Path $retryRoot ('app/' + $names.CliExecutable); $previous=[IO.File]::GetAttributes($readonly)
        [IO.File]::SetAttributes($readonly,($previous -bor [IO.FileAttributes]::ReadOnly))
        . $retryEntry
        $calls=[Collections.Generic.List[string]]::new(); $stops=[Collections.Generic.List[string]]::new(); $cause=$null
        $stopProbe = { param($verifiedCli) $stops.Add($verifiedCli) }
        try { Remove-SyncSharkPackage $retryRoot { param($v) $calls.Add([string]$v) } $stopProbe } catch { $cause=$_.Exception.GetBaseException() }
        if ($cause -isnot [ComponentModel.Win32Exception] -or $cause.NativeErrorCode -ne 5) { throw "Expected Windows access denied disposing the read-only member, got: $cause" }
        $retryTarget=Join-Path $retryRoot 'app'
        if ($calls.Count -or $stops.Count -ne 1 -or $stops[0] -cne (Join-Path $retryTarget $names.CliExecutable) -or
            [IO.File]::Exists((Join-Path $retryTarget $names.HostExecutable)) -or -not [IO.File]::Exists($readonly) -or -not [IO.File]::Exists($retryEntry)) {
            throw 'Expected verified stop once, partial runtime removal, zero unregisters and the retry entry intact.'
        }
        [IO.File]::SetAttributes($readonly,$previous)
        & (Join-Path $PSScriptRoot 'Test-SyncSharkUninstall.ps1') -Root $retryRoot -Archive $zipPath -Stop $stopProbe
        if ($stops.Count -ne 1) { throw 'Partial runtime retry attempted stop again.' }
        Write-Host 'PASS read-only disposition refused after partial removal; retry skipped stop and unregistered exactly once.'
        # A removal that leaves one runtime executable must fail the independent archive oracle.
        $mutatedRoot=Join-Path $case 'incomplete-removal'; Invoke-SetupInstall $zipPath $mutatedRoot
        $entry=Join-Path $mutatedRoot 'app/tools/SyncShark.Uninstall.ps1'; $original=[IO.File]::ReadAllText($entry)
        $needle='foreach ($file in $files) { $file.Delete() }'
        $mutation=$original.Replace($needle,('foreach ($file in $files) { if ([IO.Path]::GetFileName($file.Path) -cne "' + $names.CliExecutable + '") { $file.Delete() } }'))
        if ($mutation -ceq $original) { throw 'Partial-removal fixture did not bind.' }
        [IO.File]::WriteAllText($entry,$mutation,[Text.UTF8Encoding]::new($false))
        try { & (Join-Path $PSScriptRoot 'Test-SyncSharkUninstall.ps1') -Root $mutatedRoot -Archive $zipPath; throw 'Partial removal passed.' }
        catch { if ($_.Exception.Message -notlike ([Massdex.SyncShark.SetupMessages]::Text('uninstall.remains',[object[]]@("*\$($names.CliExecutable)")))) { throw } }
        if (-not [IO.File]::Exists($entry)) { throw 'Finalization lost its retry entry.' }
        Write-Host 'PASS finalization refused a retained runtime executable before unregistering.'
        # Independently exercise the archive-wide oracle with a leaked support file after the finalization boundary.
        $leakRoot=Join-Path $case 'incomplete-support-removal'; Invoke-SetupInstall $zipPath $leakRoot
        $entry=Join-Path $leakRoot 'app/tools/SyncShark.Uninstall.ps1'; $original=[IO.File]::ReadAllText($entry)
        $needle='foreach ($file in $support) { $file.Delete() }'
        $mutation=$original.Replace($needle,'foreach ($file in $support) { if ([IO.Path]::GetFileName($file.Path) -cne "SetupMessages.cs") { $file.Delete() } }')
        if ($mutation -ceq $original) { throw 'Partial support removal fixture did not bind.' }
        [IO.File]::WriteAllText($entry,$mutation,[Text.UTF8Encoding]::new($false))
        try { & (Join-Path $PSScriptRoot 'Test-SyncSharkUninstall.ps1') -Root $leakRoot -Archive $zipPath; throw 'Partial support removal passed.' }
        catch { if ($_.Exception.Message -cne 'Uninstall left archive member: tools/SetupMessages.cs') { throw } }
        Write-Host 'PASS independent removal oracle rejected a retained support file.'
        if ($issues.Count) { throw ($issues -join '; ') }
    }
    return
}
Add-Type -AssemblyName System.IO.Compression
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($Setup))
$stream = $assembly.GetManifestResourceStream('payload-x64.zip')
try {
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read)
    try {
        $executables = @($zip.Entries | Where-Object { $_.FullName -like '*.exe' })
        $required = @('Sync Shark.exe','syncshark.exe','Sync Shark Desktop.exe','DriveMount/SyncShark.DriveMount.exe')
        if ($executables.Count -ne $required.Count) { throw 'Unexpected number of standalone executable entry points.' }
        foreach ($name in $required) {
            $entry = $zip.GetEntry($name)
            if ($null -eq $entry -or $entry.Length -eq 0) { throw "Standalone setup omitted executable: $name" }
        }
    } finally { $zip.Dispose() }
} finally { $stream.Dispose() }
