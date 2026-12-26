# Requires Windows PowerShell 5.1, the packaged registration module and setup resources.
# Per-user house setup: the package builder fills in its own version and file hashes.
# Nothing read from the installation is treated as a record of what setup owns.
# The next version's setup reads PackageMembers below from this built file to remove only these members.
$ErrorActionPreference = 'Stop'
$script:PackageMembers = '@PUBLISHED_MEMBERS@'
$script:PackageVersion = '@PUBLISHED_VERSION@'
$script:UninstallSource = $MyInvocation.MyCommand.ScriptBlock.Ast.Extent.Text

# Return the same no-follow handle used for the hash; read-only sharing permits launching the CLI.
function Open-PackageMember([string]$Path, [string]$Hash) {
    $file = [SetupFileSystem]::OpenFile($Path)
    try {
        if ($file.Hash() -cne $Hash) { throw ([Massdex.SyncShark.SetupMessages]::Text('uninstall.changed',[object[]]@($Path))) }
        return $file
    } catch { $file.Dispose(); throw }
}

function Stop-PackageDesktop($Desktop) {
    $name = [IO.Path]::GetFileName($Desktop.Path)
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    foreach ($row in Get-CimInstance Win32_Process -Filter "Name='$name'") {
        if ((Invoke-CimMethod -InputObject $row -MethodName GetOwnerSid).Sid -ne $sid) { continue }
        $process = Get-Process -Id $row.ProcessId -ErrorAction SilentlyContinue
        if (-not $process) { continue }
        try {
            if ($Desktop.IsProcessImage($process.SafeHandle)) { $process.Kill(); $process.WaitForExit() }
        } catch { if (-not $process.HasExited) { throw } }
        finally { $process.Dispose() }
    }
}

# Verify every runtime file and hold it against change while the app and then the host are stopped.
function Stop-PackageRuntime([string]$target, $members, [scriptblock]$Stop) {
    $launch = [Collections.Generic.List[IDisposable]]::new()
    try {
        $launch.Add([SetupFileSystem]::OpenDirectory($target))
        $hostPresent = [SetupFileSystem]::Exists((Join-Path $target '@HOST@'))
        $desktop = $null; $launcher = $null
        foreach ($member in $members) {
            if ([IO.Path]::GetFileName($member.Path) -cne $member.Path) { continue }
            $path = Join-Path $target $member.Path
            if (-not $hostPresent -and ($member.Path -cne '@DESKTOP@' -or -not [SetupFileSystem]::Exists($path))) { continue }
            $verified = Open-PackageMember $path $member.Hash
            $launch.Add($verified)
            if ($member.Path -ceq '@CLI@') { $launcher = $verified.Path }
            if ($member.Path -ceq '@DESKTOP@') { $desktop = $verified }
        }
        if ($desktop) { Stop-PackageDesktop $desktop }
        if ($hostPresent) {
            if (-not $launcher) { throw ([Massdex.SyncShark.SetupMessages]::Text('payload.missing',[object[]]@('@CLI@'))) }
            & $Stop $launcher
        }
    } finally { foreach ($handle in $launch) { $handle.Dispose() } }
}

function Remove-SyncSharkPackage([string]$Root, [scriptblock]$Unregister, [scriptblock]$Stop) {
    $version = $script:PackageVersion
    if ($version -cnotmatch '^\d+\.\d+\.\d+$') { throw ([Massdex.SyncShark.SetupMessages]::Text('uninstall.unbuilt',[object[]]@())) }
    $members = ConvertFrom-Json ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($script:PackageMembers)))
    $target = [IO.Path]::GetFullPath((Join-Path $Root '@PROGRAM@'))
    $held = [Collections.Generic.List[IDisposable]]::new()
    try {
        # Pin ordinary ancestors and share the setup claim through the last filesystem effect.
        foreach ($handle in [SetupFileSystem]::OpenAncestry($Root, $false)) { $held.Add($handle) }
        $held.Add([SetupFileSystem]::OpenClaim((Join-Path $Root '@SETUPLOCK@')))
        if ($Stop) { Stop-PackageRuntime $target $members $Stop }
        # The host goes first: a removal that stopped halfway then has no host left to stop when it is run again. What the
        # uninstaller itself needs goes last.
        $support = [IO.Path]::GetDirectoryName('@UNINSTALL@')
        $runtime = @($members | Where-Object { [IO.Path]::GetDirectoryName($_.Path) -cne $support })
        $runtime = @($runtime | Where-Object { $_.Path -ceq '@HOST@' }) + @($runtime | Where-Object { $_.Path -cne '@HOST@' })
        $self = [SetupFileSystem]::Hash([IO.MemoryStream]::new([Text.Encoding]::UTF8.GetBytes($script:UninstallSource)))
        $last = @($members | Where-Object { [IO.Path]::GetDirectoryName($_.Path) -ceq $support }) + @([pscustomobject]@{Path='@UNINSTALL@';Hash=$self})
        Remove-SyncSharkMembers $target $runtime $last -Strict -BeforeLast {
            param($files, $lastFiles)
            # Refuse finalization while a declared runtime member or an unremovable support file remains.
            foreach ($file in $files) { if ([SetupFileSystem]::Exists($file.Path)) { throw ([Massdex.SyncShark.SetupMessages]::Text('uninstall.remains',[object[]]@($file.Path))) } }
            foreach ($file in $lastFiles) {
                if ([IO.File]::GetAttributes($file.Path) -band [IO.FileAttributes]::ReadOnly) { throw ([Massdex.SyncShark.SetupMessages]::Text('uninstall.readonly',[object[]]@($file.Path))) }
            }
            & $Unregister $version
        }
    } finally { foreach ($item in $held) { $item.Dispose() } }
}

$script:StopPackageHost = {
    param($verifiedCli)
    & $verifiedCli ('@HOSTSTOP@'.Split(' '))
    if ($LASTEXITCODE -ne 0) { throw ([Massdex.SyncShark.SetupMessages]::Text('host.stop',[object[]]@())) }
}

if ($MyInvocation.InvocationName -ne '.') {
    $root = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) '@PRODUCT@'
    $activeRoot = Join-Path $root '@PROGRAM@'
    Import-Module (Join-Path $activeRoot '@REGISTRATION@') -Force
    $sources = @('SetupFileSystem.cs','SetupMessages.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
    Add-Type -Path $sources -ReferencedAssemblies ([System.Xml.XmlDocument].Assembly.Location)
    [Massdex.SyncShark.SetupMessages]::Load((Join-Path $PSScriptRoot 'setup-strings.xml'))
    Remove-SyncSharkPackage $root {
        param($v)
        Invoke-SyncSharkAppRegistration $v Remove -DesktopExecutable '@DESKTOP@' -ProductRoot $root -UninstallEntry '@UNINSTALL@'
        Invoke-SyncSharkAppRegistration $v VerifyAbsent -DesktopExecutable '@DESKTOP@' -ProductRoot $root -UninstallEntry '@UNINSTALL@'
    } $script:StopPackageHost
}
