#Requires -Version 5.1
# Per-user Windows registration shared by the house setup and its uninstall entry.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-SyncSharkNormalizedPath([string]$Path) {
    [IO.Path]::GetFullPath($Path).TrimEnd([IO.Path]::DirectorySeparatorChar,
        [IO.Path]::AltDirectorySeparatorChar)
}

# The release preflight also calls this module without the installer assembly loaded.
function Get-SyncSharkTreeError([string]$Key, [string]$Root) {
    $messages = [xml](Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../Installer/setup-strings.xml'))
    $messages.SelectSingleNode("/messages/message[@key='$Key']").InnerText -f $Root
}

function Assert-SyncSharkOrdinaryTree([string]$Root, [switch]$AllowMissing, [switch]$RootOnly) {
    if (-not (Test-Path -LiteralPath $Root)) {
        if ($AllowMissing) { return }
        throw (Get-SyncSharkTreeError 'directory.missing' $Root)
    }
    $rootItem = Get-Item -LiteralPath $Root -Force
    if (-not $rootItem.PSIsContainer) { throw (Get-SyncSharkTreeError 'directory.expected' $Root) }
    if (($rootItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw (Get-SyncSharkTreeError 'directory.reparse' $Root)
    }
    if ($RootOnly) { return }
    $reparse = Get-ChildItem -LiteralPath $Root -Force -Recurse |
        Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 } |
        Select-Object -First 1
    if ($reparse) { throw "Mutable tree contains a reparse point: $($reparse.FullName)" }
}

function Get-SyncSharkJunctionTarget([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.LinkType -cne 'Junction') { throw "Expected a junction: $Path" }
    Get-SyncSharkNormalizedPath ([string]$item.Target)
}

function Resolve-SyncSharkProductRoot([string]$TestProductRoot) {
    if ([string]::IsNullOrWhiteSpace($TestProductRoot)) {
        $localApplicationData = [Environment]::GetFolderPath('LocalApplicationData')
        if ([string]::IsNullOrWhiteSpace($localApplicationData) -or
            ([IO.Path]::GetFullPath($localApplicationData) -ine $localApplicationData)) {
            throw 'The current Windows user has no absolute LocalApplicationData folder.'
        }
        return Join-Path $localApplicationData 'Massdex\SyncShark'
    }
    if ($env:SYNC_SHARK_RELEASE_TEST_MODE -cne '1') {
        throw 'The test product-root seam is disabled.'
    }
    $testBase = Join-Path ([IO.Path]::GetTempPath()) 'sync-shark-release-tests'
    $base = (Get-SyncSharkNormalizedPath $testBase) + [IO.Path]::DirectorySeparatorChar
    $resolved = Get-SyncSharkNormalizedPath $TestProductRoot
    if (-not $resolved.StartsWith($base, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The test product root must be a child of the fixed Sync Shark release-test root.'
    }
    $resolved
}

function Send-SyncSharkEnvironmentChange {
    if (-not ('SyncShark.EnvironmentNotice' -as [type])) {
        Add-Type -Namespace SyncShark -Name EnvironmentNotice -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
public static extern IntPtr SendMessageTimeout(IntPtr window, uint message, UIntPtr wParam,
    string setting, uint flags, uint timeoutMs, out UIntPtr result);
'@
    }
    $result = [UIntPtr]::Zero
    # Bound each synchronous recipient to the five-second hung-thread interval in the Win32 SendMessageTimeoutW remarks.
    [void][SyncShark.EnvironmentNotice]::SendMessageTimeout([IntPtr]0xffff, 0x1a, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref]$result)
}

function Update-SyncSharkUserPath([string]$Runtime, [string]$Operation) {
    $key = 'HKCU:\Environment'
    if (!(Test-Path -LiteralPath $key)) {
        if ($Operation -eq 'Remove') { return }
        if ($Operation -eq 'Verify') { throw ([Massdex.SyncShark.SetupMessages]::Text('path.missing',[object[]]@())) }
        New-Item -Path $key | Out-Null
    }
    $registry = Get-Item -LiteralPath $key
    try {
        $raw = $registry.GetValue('Path', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if ($null -ne $raw -and $raw -isnot [string]) { throw ([Massdex.SyncShark.SetupMessages]::Text('path.invalid',[object[]]@())) }
        $kind = if ($null -eq $raw) { 'ExpandString' } else { $registry.GetValueKind('Path') }
    } finally { if ($registry -is [IDisposable]) { $registry.Dispose() } }
    $runtimeEntry = if ($Runtime.Contains(';')) { '"' + $Runtime + '"' } else { $Runtime }
    $keep = [Collections.Generic.List[string]]::new()
    if ($raw) {
        # A quoted directory can contain a semicolon. Keep foreign entries verbatim, including empty ones.
        foreach ($field in [regex]::Matches(';' + $raw, ';((?:[^";]|"[^"]*(?:"|$))*)')) {
            $entry = $field.Groups[1].Value
            if ($Operation -eq 'Remove') {
                if ($entry -cne $runtimeEntry) { $keep.Add($entry) }
                continue
            }
            $path = $entry.Trim().Trim('"')
            if ($kind -eq 'ExpandString') { $path = [Environment]::ExpandEnvironmentVariables($path) }
            if ($path -match '^(?:[a-z]:[\\/]|[\\/]{2})') {
                try { $path = Get-SyncSharkNormalizedPath $path } catch { $path = $null }
            }
            if ([string]::Equals($path, $Runtime, [StringComparison]::OrdinalIgnoreCase)) { return }
        }
    }
    if ($Operation -eq 'Verify') { throw ([Massdex.SyncShark.SetupMessages]::Text('path.cli',[object[]]@())) }
    $updated = if ($Operation -eq 'Remove') { $keep -join ';' } elseif ($raw) { $raw + ';' + $runtimeEntry } else { $runtimeEntry }
    if ($updated -ceq [string]$raw) { return }
    New-ItemProperty -LiteralPath $key -Name Path -Value $updated -PropertyType $kind -Force | Out-Null
    Send-SyncSharkEnvironmentChange
}

function Update-SyncSharkStartup($oldRuntime,$PreviousTarget,$runtime,$HostExecutable,$DesktopExecutable) {
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    $entries = Get-ItemProperty -LiteralPath $runKey -ErrorAction SilentlyContinue
    $desktopName = [IO.Path]::GetFileNameWithoutExtension($DesktopExecutable)
    foreach ($name in 'Sync Shark','Sync Shark AutoSync') {
        if (-not $entries -or -not ($entry = $entries.PSObject.Properties[$name])) { continue }
        if ($entry.Value -notmatch '^(?:"([^"]+)"|(.+?\.exe))(?=\s|$)(.*)$') { continue }
        $exe = $Matches[1] + $Matches[2]; $arguments = $Matches[3]
        $directory = [IO.Path]::GetDirectoryName($exe)
        $leaf = [IO.Path]::GetFileName($exe)
        if ($directory -ine $runtime) {
            if (-not $PreviousTarget -or $PreviousTarget -ieq $runtime -or $directory -notin @($oldRuntime,$PreviousTarget)) { continue }
            if ($leaf -notin @($HostExecutable,$DesktopExecutable,'syncshark.exe')) { continue }
            Set-ItemProperty -LiteralPath $runKey -Name $name -Value ('"' + (Join-Path $runtime $leaf) + '"' + $arguments)
        }
        # Older Desktop switches used the host name. Never rename a host or foreign command.
        # Legacy: these old values were written with the tray switch of that time, so they keep their own spelling.
        if ($name -eq 'Sync Shark' -and $leaf -ieq $DesktopExecutable -and $arguments -in @('',' --tray') -and -not $entries.PSObject.Properties[$desktopName]) {
            Rename-ItemProperty -LiteralPath $runKey -Name $name -NewName $desktopName
        }
    }
}

function Get-SyncSharkExplorerContract {
(Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../ExplorerMenu/contract.json') | ConvertFrom-Json)
}

function Read-SyncSharkSetupPackage($Runtime,$Version) {
    Invoke-SyncSharkExplorerRegistration Candidate $Runtime $Version $null (Get-SyncSharkExplorerContract)
}

function Invoke-SyncSharkExplorerRegistration([string]$Operation,[string]$Runtime,[string]$Version,[string]$DesktopExecutable,$Contract,$Candidate) {
    . (Join-Path $PSScriptRoot '../ExplorerMenu/Registration.ps1')
    $roles = (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'SyncShark.SignerIdentity.json') | ConvertFrom-Json).roles
    Add-Type -Path (Join-Path $PSScriptRoot '../ExplorerMenu/SyncShark.IdentityPackage.cs')
    Invoke-ExplorerPackage $Operation $Runtime $Version $DesktopExecutable $roles.package.subject $roles.publisher.subject $Contract ([SyncSharkIdentityPackage]::LauncherName) $roles.package.thumbprints[-1] $Candidate
}

function Invoke-SyncSharkAppRegistration {
    param([string]$Version,[ValidateSet('Register','Remove','Verify','VerifyAbsent')][string]$Operation,[Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9 .-]+[.]exe$')][string]$HostExecutable,
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9 .-]+[.]exe$')][string]$DesktopExecutable,
        [Parameter(Mandatory)][string]$ProductRoot,[Parameter(Mandatory)][string]$UninstallEntry,[string]$PreviousTarget,$Candidate)
    if ($Version -cnotmatch '^\d+\.\d+\.\d+$') { throw ([Massdex.SyncShark.SetupMessages]::Text('registration.version',[object[]]@())) }
    $root=Get-SyncSharkNormalizedPath $ProductRoot
    if ($root -ine $ProductRoot -or [IO.Path]::IsPathRooted($UninstallEntry) -or $UninstallEntry -notmatch '^(?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_.-]+[.]ps1$') { throw ([Massdex.SyncShark.SetupMessages]::Text('registration.paths',[object[]]@())) }
    $runtime = Join-Path $root 'app'
    $oldRuntime = Join-Path $root 'active'
    $executable = Join-Path $runtime $DesktopExecutable
    $hostPath = Join-Path $runtime $HostExecutable
    $oldExecutable = Join-Path $oldRuntime 'SyncShark.exe'
    $uninstall = '"' + (Join-Path ([Environment]::GetFolderPath('System')) 'WindowsPowerShell\v1.0\powershell.exe') + '" -NoProfile -ExecutionPolicy Bypass -File "' +
        (Join-Path $runtime $UninstallEntry) + '"'
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Massdex.SyncShark'
    $shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Massdex\Sync Shark.lnk'
    $owner = 'Massdex.SyncShark:' + $root
    # Desktop's Start with Windows value; only its exact own command is removed with the install.
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    $startupName = [IO.Path]::GetFileNameWithoutExtension($DesktopExecutable)
    # The Run key and its values are optional; read errors on a present key stay loud.
    $runValues = if (Test-Path -LiteralPath $runKey) { Get-ItemProperty -LiteralPath $runKey }
    $startup = if ($runValues) { $runValues.PSObject.Properties[$startupName] }
    # The launch contract, read once: Desktop writes its tray switch from it, so ownership is tested with the same value,
    # and the Explorer registration takes its identity from it.
    $contract = Get-SyncSharkExplorerContract
    $ownStartup = $startup -and $startup.Value -in @(('"' + $executable + '"'),('"' + $executable + '" ' + $contract.TrayArgument))
    $values = @{ DisplayName='Sync Shark'; DisplayVersion=$Version; Publisher='Massdex';
        InstallLocation=$runtime; UninstallString=$uninstall; SyncSharkOwner=$owner }
    $existing = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue
    # An empty key can survive creation before the first value; provider metadata is not a value.
    $keyExists = Test-Path -LiteralPath $key
    $emptyKey = $false
    if ($keyExists) {
        $registryKey = Get-Item -LiteralPath $key -ErrorAction Stop
        try { $emptyKey = $registryKey.ValueCount -eq 0 -and $registryKey.SubKeyCount -eq 0 }
        finally { if ($registryKey -is [IDisposable]) { $registryKey.Dispose() } }
    }
    if ($keyExists -and -not $emptyKey -and ($null -eq $existing -or $null -eq $existing.PSObject.Properties['SyncSharkOwner'] -or
            $existing.SyncSharkOwner -cne $owner)) {
        throw ([Massdex.SyncShark.SetupMessages]::Text('registration.owned',[object[]]@()))
    }
    $shell = New-Object -ComObject WScript.Shell
    try {
        $link = $null
        if (Test-Path -LiteralPath $shortcut) {
            $item = Get-Item -LiteralPath $shortcut -Force
            if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw ([Massdex.SyncShark.SetupMessages]::Text('shortcut.ordinary',[object[]]@()))
            }
            $link = $shell.CreateShortcut($shortcut)
            $ours = $link.TargetPath -ieq $executable -and $link.Arguments -ceq ''
            $predecessor = $link.TargetPath -ieq $oldExecutable -and $link.Arguments -in @('', '--cli engine host start --yes')
            $previousHost = $link.TargetPath -in @($hostPath,(Join-Path $oldRuntime $HostExecutable),(Join-Path $oldRuntime $DesktopExecutable)) -and $link.Arguments -ceq ''
            if (!$ours -and !$predecessor -and !$previousHost) {
                throw ([Massdex.SyncShark.SetupMessages]::Text('shortcut.owned',[object[]]@()))
            }
        }
        if ($Operation -eq 'Register') {
            Assert-SyncSharkOrdinaryTree $runtime -RootOnly
            if (-not (Test-Path -LiteralPath (Join-Path $runtime $UninstallEntry) -PathType Leaf)) {
                throw ([Massdex.SyncShark.SetupMessages]::Text('registration.uninstall',[object[]]@()))
            }
            if (-not $keyExists) { New-Item -Path $key | Out-Null }
            # Ownership precedes descriptive fields so an interrupted owned write can be replayed.
            New-ItemProperty -LiteralPath $key -Name 'SyncSharkOwner' -Value $owner -PropertyType String -Force | Out-Null
            foreach ($name in $values.Keys | Where-Object { $_ -cne 'SyncSharkOwner' }) {
                New-ItemProperty -LiteralPath $key -Name $name -Value $values[$name] -PropertyType String -Force | Out-Null
            }
            if ($null -eq $link) {
                $folder = Split-Path -Parent $shortcut
                Assert-SyncSharkOrdinaryTree $folder -RootOnly -AllowMissing
                [void][IO.Directory]::CreateDirectory($folder)
                $link = $shell.CreateShortcut($shortcut)
            }
            $link.TargetPath=$executable; $link.Arguments=''; $link.WorkingDirectory=$runtime; $link.Save()
            Update-SyncSharkUserPath $runtime $Operation
            if ($PreviousTarget -and $PreviousTarget -ine $runtime) {
                Update-SyncSharkUserPath $oldRuntime Remove
            }
            Update-SyncSharkStartup $oldRuntime $PreviousTarget $runtime $HostExecutable $DesktopExecutable
        } elseif ($Operation -eq 'Remove') {
            Update-SyncSharkUserPath $runtime $Operation
            if ($null -ne $link) { Remove-Item -LiteralPath $shortcut }
            if ($ownStartup) { Remove-ItemProperty -LiteralPath $runKey -Name $startupName }
        } elseif ($Operation -eq 'VerifyAbsent') {
            if ($null -ne $link -or $keyExists -or $ownStartup) { throw ([Massdex.SyncShark.SetupMessages]::Text('registration.remains',[object[]]@())) }
        } else {
            if ($null -eq $link -or $null -eq $existing) { throw ([Massdex.SyncShark.SetupMessages]::Text('registration.missing',[object[]]@())) }
            if ($link.TargetPath -ine $executable -or $link.Arguments -cne '') { throw ([Massdex.SyncShark.SetupMessages]::Text('shortcut.target',[object[]]@())) }
            foreach ($name in $values.Keys) {
                if ($existing.$name -cne $values[$name]) { throw ([Massdex.SyncShark.SetupMessages]::Text('registration.differs',[object[]]@($name))) }
            }
            Update-SyncSharkUserPath $runtime $Operation
        }
        Invoke-SyncSharkExplorerRegistration $Operation $runtime $Version $DesktopExecutable $contract $Candidate
        # Keep the Apps & Features retry entry until Explorer removal has verified absence.
        if ($Operation -eq 'Remove' -and $keyExists) { Remove-Item -LiteralPath $key }
    } finally {
        if ($null -ne $link -and [Runtime.InteropServices.Marshal]::IsComObject($link)) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($link) }
        if ([Runtime.InteropServices.Marshal]::IsComObject($shell)) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
    }
}

Export-ModuleMember -Function Read-SyncSharkSetupPackage, Get-SyncSharkNormalizedPath, Assert-SyncSharkOrdinaryTree, Get-SyncSharkJunctionTarget, Resolve-SyncSharkProductRoot, Invoke-SyncSharkAppRegistration
