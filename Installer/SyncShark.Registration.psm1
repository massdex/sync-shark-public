# Requires Windows PowerShell 5.1 or later with in-box cmdlets, and SetupMessages loaded before the first call; removal also
# needs SetupFileSystem. What setup and uninstall share: the per-user Windows registration and the removal of listed program
# files. Both import the built copy: tools/Build-SyncSharkSetup.ps1
# fills in the facts below and puts ExplorerMenu/Registration.ps1 and Installer/SetupApproval.ps1 in front.
#Requires -Version 5.1
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:RegistrationFacts = '@REGISTRATION_FACTS@'
# The programs and the command that start sync at sign-in.
$script:HostProgram = '@HOST@'; $script:CliProgram = '@CLI@'; $script:HostStart = '@HOSTSTART@'
$script:RunKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

function Get-SyncSharkNormalizedPath([string]$Path) {
    [IO.Path]::GetFullPath($Path).TrimEnd([IO.Path]::DirectorySeparatorChar,
        [IO.Path]::AltDirectorySeparatorChar)
}

function Assert-SyncSharkOrdinaryTree([string]$Root, [switch]$AllowMissing, [switch]$RootOnly) {
    if (-not (Test-Path -LiteralPath $Root)) {
        if ($AllowMissing) { return }
        throw ([Massdex.SyncShark.SetupMessages]::Text('directory.missing', [object[]]@($Root)))
    }
    $rootItem = Get-Item -LiteralPath $Root -Force
    if (-not $rootItem.PSIsContainer) { throw ([Massdex.SyncShark.SetupMessages]::Text('directory.expected', [object[]]@($Root))) }
    $reparse = @($rootItem) + @(if (-not $RootOnly) { Get-ChildItem -LiteralPath $Root -Force -Recurse }) |
        Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint } | Select-Object -First 1
    if ($reparse) { throw ([Massdex.SyncShark.SetupMessages]::Text('directory.reparse', [object[]]@($reparse.FullName))) }
}

function Send-SyncSharkEnvironmentChange {
    if (-not ('SyncShark.EnvironmentNotice' -as [type])) {
        Add-Type -Namespace SyncShark -Name EnvironmentNotice -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
public static extern IntPtr SendMessageTimeout(IntPtr window, uint message, UIntPtr wParam,
    string setting, uint flags, uint timeoutMs, out UIntPtr result);
'@
    }
    # HWND_BROADCAST, WM_SETTINGCHANGE and SMTO_ABORTIFHUNG, winuser.h.
    $everyWindow = [IntPtr]0xffff; $settingChange = 0x1a; $abortIfHung = 2
    $result = [UIntPtr]::Zero
    # Bound each synchronous recipient to the five-second hung-thread interval in the Win32 SendMessageTimeoutW remarks.
    [void][SyncShark.EnvironmentNotice]::SendMessageTimeout($everyWindow, $settingChange, [UIntPtr]::Zero, 'Environment', $abortIfHung, 5000, [ref]$result)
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

# Older Desktop switches used the application name for their startup value. Never rename a host or foreign command, or the
# value the user already has under the current name. The old values keep the tray switch of their time; under the current
# name an own command becomes the one of today.
function Rename-SyncSharkStartup([string]$OldName, [string]$Name, [string[]]$Commands) {
    if ((Test-SyncSharkStartup $OldName $Commands) -and -not (Get-ItemProperty -LiteralPath $script:RunKey).PSObject.Properties[$Name]) {
        Rename-ItemProperty -LiteralPath $script:RunKey -Name $OldName -NewName $Name
    }
    if (Test-SyncSharkStartup $Name $Commands) { Set-ItemProperty -LiteralPath $script:RunKey -Name $Name -Value $Commands[1] }
}

# One Start with Windows value; true only for an exact own command. The key and its values are optional.
function Test-SyncSharkStartup([string]$Name, [string[]]$Commands) {
    if (-not (Test-Path -LiteralPath $script:RunKey)) { return $false }
    $entries = Get-ItemProperty -LiteralPath $script:RunKey
    $startup = if ($entries) { $entries.PSObject.Properties[$Name] }
    return [bool]($startup -and $startup.Value -in $Commands)
}

# The Apps & Features values when the entry is this installation's, an empty set when it holds nothing yet, and nothing when
# the key is absent. Another installation's entry is refused.
function Read-SyncSharkUninstallEntry([string]$Key, [string]$Owner) {
    if (-not (Test-Path -LiteralPath $Key)) { return }
    # An empty key can survive creation before the first value; provider metadata is not a value.
    $registryKey = Get-Item -LiteralPath $Key -ErrorAction Stop
    try { $empty = $registryKey.ValueCount -eq 0 -and $registryKey.SubKeyCount -eq 0 }
    finally { if ($registryKey -is [IDisposable]) { $registryKey.Dispose() } }
    if ($empty) { return [pscustomobject]@{} }
    $existing = Get-ItemProperty -LiteralPath $Key -ErrorAction SilentlyContinue
    if ($null -eq $existing -or $null -eq $existing.PSObject.Properties['SyncSharkOwner'] -or $existing.SyncSharkOwner -cne $Owner) {
        throw ([Massdex.SyncShark.SetupMessages]::Text('registration.owned', [object[]]@()))
    }
    return $existing
}

function Write-SyncSharkUninstallEntry([string]$Key, $Values) {
    if (-not (Test-Path -LiteralPath $Key)) { New-Item -Path $Key | Out-Null }
    # Ownership comes first in Values, before the descriptive fields, so an interrupted owned write can be replayed.
    foreach ($name in $Values.Keys) {
        New-ItemProperty -LiteralPath $Key -Name $name -Value $Values[$name] -PropertyType String -Force | Out-Null
    }
}

# The Start menu link when it exists and starts this Desktop; nothing when it is absent. Another application's link is refused.
function Read-SyncSharkShortcut($Shell, [string]$Path, [string]$Executable) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw ([Massdex.SyncShark.SetupMessages]::Text('shortcut.ordinary', [object[]]@()))
    }
    $link = $Shell.CreateShortcut($Path)
    if ($link.TargetPath -ine $Executable -or $link.Arguments -cne '') {
        Clear-SyncSharkComObject $link
        throw ([Massdex.SyncShark.SetupMessages]::Text('shortcut.owned', [object[]]@()))
    }
    return $link
}

function New-SyncSharkShortcut($Shell, [string]$Path) {
    $folder = Split-Path -Parent $Path
    Assert-SyncSharkOrdinaryTree $folder -RootOnly -AllowMissing
    [void][IO.Directory]::CreateDirectory($folder)
    return $Shell.CreateShortcut($Path)
}

function Clear-SyncSharkComObject($Object) {
    if ($null -ne $Object -and [Runtime.InteropServices.Marshal]::IsComObject($Object)) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($Object) }
}

function Get-SyncSharkRegistrationFacts { ConvertFrom-Json $script:RegistrationFacts }

function Get-SyncSharkUntrustedCertificates([string]$Runtime, [string]$HostExecutable) {
    $facts = Get-SyncSharkRegistrationFacts
    Get-ExplorerUntrustedCertificate (Join-Path $Runtime $HostExecutable) $facts.publisher
    Get-ExplorerUntrustedCertificate (Join-Path $Runtime $facts.packageFile) $facts.package
}

function Read-SyncSharkSetupPackage([string]$Runtime, [string]$Version) {
    Read-ExplorerCandidate $Runtime $Version (Get-SyncSharkRegistrationFacts)
}

# Opens one listed member for deletion, with its folders; an earlier stopped removal can have left those without the file.
# Nothing when the file is missing or its bytes differ; -Strict refuses a changed one.
function Open-SyncSharkMember([string]$Folder, $Member, $Folders, [switch]$Strict) {
    $path = [IO.Path]::GetFullPath((Join-Path $Folder $Member.Path))
    if (-not $path.StartsWith(($Folder + [IO.Path]::DirectorySeparatorChar), [StringComparison]::OrdinalIgnoreCase)) { throw ([Massdex.SyncShark.SetupMessages]::Text('manifest.invalid', [object[]]@())) }
    for ($parent = [IO.Path]::GetDirectoryName($path); -not $Folders.ContainsKey($parent); $parent = [IO.Path]::GetDirectoryName($parent)) {
        if ([SetupFileSystem]::Exists($parent)) { $Folders.Add($parent, [SetupFileSystem]::OpenMutableDirectory($parent)) }
    }
    if (-not [SetupFileSystem]::Exists($path)) { return }
    $file = [SetupFileSystem]::OpenMutableFile($path)
    $unchanged = $false
    try { $unchanged = $file.Hash() -ceq $Member.Hash } finally { if (-not $unchanged) { $file.Dispose() } }
    if ($unchanged) { return $file }
    if ($Strict) { throw ([Massdex.SyncShark.SetupMessages]::Text('uninstall.changed', [object[]]@($path))) }
}

# Deletes exactly the listed members, proven by their bytes before the first deletion, and the folders this empties.
# Last holds the members that carry the record of the others. They go after BeforeLast, which gets both groups of held files;
# without -Strict they go only when every other member was found unchanged.
function Remove-SyncSharkMembers([string]$Folder, $Members, $Last, [switch]$Strict, [scriptblock]$BeforeLast) {
    $files = [Collections.Generic.List[object]]::new(); $lastFiles = [Collections.Generic.List[object]]::new()
    $folders = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
    try {
        $folders.Add($Folder, [SetupFileSystem]::OpenMutableDirectory($Folder))
        foreach ($member in $Members) { if ($file = Open-SyncSharkMember $Folder $member $folders -Strict:$Strict) { $files.Add($file) } }
        if ($Strict -or $files.Count -eq @($Members).Count) {
            foreach ($member in $Last) { if ($file = Open-SyncSharkMember $Folder $member $folders -Strict:$Strict) { $lastFiles.Add($file) } }
        }
        foreach ($file in $files) { $file.Delete() }
        if ($BeforeLast) { & $BeforeLast $files $lastFiles }
        foreach ($file in $lastFiles) { $file.Delete() }
        foreach ($path in @($folders.Keys | Sort-Object Length -Descending)) {
            # Foreign contents keep the folder. Deletion itself is handle-bound and non-recursive.
            try { $folders[$path].Delete() } catch [ComponentModel.Win32Exception] {
                if ($_.Exception.GetBaseException().NativeErrorCode -ne [SetupFileSystem]::DirectoryNotEmpty) { throw }
            }
        }
    } finally { foreach ($item in @($files) + @($lastFiles) + @($folders.Values)) { $item.Dispose() } }
}

function Invoke-SyncSharkAppRegistration {
    param([string]$Version, [ValidateSet('Register','Remove','Verify','VerifyAbsent')][string]$Operation,
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9 .-]+[.]exe$')][string]$DesktopExecutable,
        [Parameter(Mandatory)][string]$ProductRoot, [Parameter(Mandatory)][string]$UninstallEntry, $Candidate)
    if ($Version -cnotmatch '^\d+\.\d+\.\d+$') { throw ([Massdex.SyncShark.SetupMessages]::Text('registration.version', [object[]]@())) }
    $root = Get-SyncSharkNormalizedPath $ProductRoot
    if ($root -ine $ProductRoot -or [IO.Path]::IsPathRooted($UninstallEntry) -or $UninstallEntry -notmatch '^(?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_.-]+[.]ps1$') { throw ([Massdex.SyncShark.SetupMessages]::Text('registration.paths', [object[]]@())) }
    $facts = Get-SyncSharkRegistrationFacts
    $product = $facts.contract.PackageName
    $runtime = Join-Path $root $facts.programFolder
    $executable = Join-Path $runtime $DesktopExecutable
    $uninstaller = Join-Path $runtime $UninstallEntry
    $uninstall = '"' + (Join-Path ([Environment]::GetFolderPath('System')) 'WindowsPowerShell\v1.0\powershell.exe') + '" -NoProfile -ExecutionPolicy Bypass -File "' + $uninstaller + '"'
    $key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$product"
    $values = [ordered]@{ SyncSharkOwner = "${product}:$root"; DisplayName = $facts.appName; DisplayVersion = $Version; Publisher = $facts.vendor
        InstallLocation = $runtime; UninstallString = $uninstall }
    $shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) (Join-Path $facts.vendor ($facts.appName + '.lnk'))
    $startupName = [IO.Path]::GetFileNameWithoutExtension($DesktopExecutable)
    $hostProgram = Join-Path $runtime $script:HostProgram
    # What the two switches of Settings write, and the forms older versions left.
    $startups = @{
        $startupName = "`"$executable`"", "`"$executable`" $($facts.contract.TrayArgument)"
        ([IO.Path]::GetFileNameWithoutExtension($hostProgram)) = "`"$hostProgram`"", "`"$hostProgram`" --notify-ready", "`"$(Join-Path $runtime $script:CliProgram)`" $script:HostStart"
    }
    $ownStartups = @($startups.Keys | Where-Object { Test-SyncSharkStartup $_ $startups[$_] })
    $shell = New-Object -ComObject WScript.Shell
    $link = $null
    try {
        # Both ownership checks come before the first change.
        $entry = Read-SyncSharkUninstallEntry $key $values.SyncSharkOwner
        $link = Read-SyncSharkShortcut $shell $shortcut $executable
        switch ($Operation) {
            'Register' {
                Assert-SyncSharkOrdinaryTree $runtime -RootOnly
                if (-not (Test-Path -LiteralPath $uninstaller -PathType Leaf)) { throw ([Massdex.SyncShark.SetupMessages]::Text('registration.uninstall', [object[]]@())) }
                Write-SyncSharkUninstallEntry $key $values
                if (-not $link) { $link = New-SyncSharkShortcut $shell $shortcut }
                $link.TargetPath = $executable; $link.Arguments = ''; $link.WorkingDirectory = $runtime
                $link.Save()
                Update-SyncSharkUserPath $runtime $Operation
                Rename-SyncSharkStartup $facts.appName $startupName $startups[$startupName]
                Register-ExplorerPackage $runtime $Version $DesktopExecutable $facts $Candidate
            }
            'Verify' {
                if ($null -eq $link -or $null -eq $entry) { throw ([Massdex.SyncShark.SetupMessages]::Text('registration.missing', [object[]]@())) }
                foreach ($name in $values.Keys) {
                    if (-not $entry.PSObject.Properties[$name] -or $entry.$name -cne $values[$name]) { throw ([Massdex.SyncShark.SetupMessages]::Text('registration.differs', [object[]]@($name))) }
                }
                Update-SyncSharkUserPath $runtime $Operation
                Assert-ExplorerPackage $runtime $Version $DesktopExecutable $facts $Candidate
            }
            'Remove' {
                Update-SyncSharkUserPath $runtime $Operation
                if ($link) { Remove-Item -LiteralPath $shortcut }
                foreach ($name in $ownStartups) { Remove-ItemProperty -LiteralPath $script:RunKey -Name $name }
                Remove-ExplorerPackage $facts
                # Keep the Apps & Features retry entry until Explorer removal has verified absence.
                if ($entry) { Remove-Item -LiteralPath $key }
            }
            'VerifyAbsent' {
                if ($link -or $entry -or $ownStartups.Count) { throw ([Massdex.SyncShark.SetupMessages]::Text('registration.remains', [object[]]@())) }
                Assert-ExplorerAbsent $facts
            }
        }
    } finally {
        Clear-SyncSharkComObject $link
        Clear-SyncSharkComObject $shell
    }
}

# For the option in Settings: true while something of the administrator approval is missing for the installed program. It asks
# the user only with -Request. The Explorer menu needs the trusted certificate, so it is registered once that is approved.
# Nothing else is registered again: the user may have removed the Start menu link, the PATH entry or the startup value.
function Invoke-SyncSharkApproval([switch]$Request) {
    Add-Type -Path (Join-Path $PSScriptRoot 'SetupMessages.cs') -ReferencedAssemblies ([System.Xml.XmlDocument].Assembly.Location)
    [Massdex.SyncShark.SetupMessages]::Load((Join-Path $PSScriptRoot 'setup-strings.xml'))
    $runtime = Join-Path (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) '@PRODUCT@') '@PROGRAM@'
    $untrusted = @(Get-SyncSharkUntrustedCertificates $runtime '@HOST@')
    if ($Request) {
        $fault = Request-SetupApproval $untrusted 3>&1
        if ($fault) { throw "$fault" }
        if ($untrusted.Count) {
            $untrusted = @(Get-SyncSharkUntrustedCertificates $runtime '@HOST@')
            if (-not $untrusted.Count) { $null = Register-ExplorerPackage $runtime '@PUBLISHED_VERSION@' '@DESKTOP@' (Get-SyncSharkRegistrationFacts) }
        }
    }
    return [bool](Get-SetupMissingApproval $untrusted)
}

Export-ModuleMember -Function Invoke-SyncSharkApproval, Remove-SyncSharkMembers, Read-SyncSharkSetupPackage, Get-SyncSharkUntrustedCertificates, Get-SyncSharkNormalizedPath, Assert-SyncSharkOrdinaryTree, Invoke-SyncSharkAppRegistration
