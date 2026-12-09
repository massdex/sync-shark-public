# Requires Windows PowerShell 5.1, the packaged registration module and setup resources.
# Per-user house setup: the package builder fills in its own version and file hashes.
# Nothing read from the installation is treated as a record of what setup owns.
# The next version's setup reads PackageMembers below from this built file to remove only these members.
$ErrorActionPreference = 'Stop'
$script:PackageMembers = '@PUBLISHED_MEMBERS@'
$script:PackageVersion = '@PUBLISHED_VERSION@'
$script:UninstallSource = $MyInvocation.MyCommand.ScriptBlock.Ast.Extent.Text

# Return the same no-follow handle used for the hash; read-only sharing permits launching the CLI.
function Open-PackageMember([string]$Path, [string]$Hash, [switch]$ForStop) {
    $file = if ($ForStop) { [SetupFileSystem]::OpenFile($Path) } else { [SetupFileSystem]::OpenMutableFile($Path) }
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

function Remove-SyncSharkPackage([string]$Root, [scriptblock]$Unregister, [scriptblock]$Stop) {
    $version = $script:PackageVersion
    if ($version -cnotmatch '^\d+\.\d+\.\d+$') { throw ([Massdex.SyncShark.SetupMessages]::Text('uninstall.unbuilt',[object[]]@())) }
    $members = ConvertFrom-Json ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($script:PackageMembers)))
    $target = [IO.Path]::GetFullPath((Join-Path $Root 'app'))
    $held = [Collections.Generic.List[IDisposable]]::new(); $files = [Collections.Generic.List[object]]::new()
    $support = [Collections.Generic.List[object]]::new()
    $dirs = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        # Pin ordinary ancestors and share the setup claim through the last filesystem effect.
        foreach ($handle in [SetupFileSystem]::OpenAncestry($Root, $false)) { $held.Add($handle) }
        $ancestry = [Collections.Generic.Stack[string]]::new()
        $held.Add([SetupFileSystem]::OpenSetupClaim((Join-Path $Root '@SETUPLOCK@')))
        $self = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($script:UninstallSource))).Replace('-','')
        if ($Stop) {
            $launch = [Collections.Generic.List[IDisposable]]::new()
            try {
                $launch.Add([SetupFileSystem]::OpenDirectory($target))
                $hostPresent = [SetupFileSystem]::Exists((Join-Path $target '@HOST@'))
                $desktop = $null; $launcher = $null
                foreach ($member in $members) {
                    if ([IO.Path]::GetFileName($member.Path) -cne $member.Path) { continue }
                    $path = Join-Path $target $member.Path
                    if (-not $hostPresent -and ($member.Path -cne '@DESKTOP@' -or -not [SetupFileSystem]::Exists($path))) { continue }
                    $verified = Open-PackageMember $path $member.Hash -ForStop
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
        $all = @($members) + @([pscustomobject]@{Path='@UNINSTALL@';Hash=$self})
        foreach ($member in $all) {
            $path = [IO.Path]::GetFullPath((Join-Path $target $member.Path))
            if (-not $path.StartsWith(($target + [IO.Path]::DirectorySeparatorChar),[StringComparison]::OrdinalIgnoreCase)) { throw ([Massdex.SyncShark.SetupMessages]::Text('manifest.invalid',[object[]]@())) }
            $ancestry.Clear()
            for ($dir=[IO.DirectoryInfo]::new([IO.Path]::GetDirectoryName($path)); $dir -and -not $dirs.ContainsKey($dir.FullName); $dir=$dir.Parent) {
                $ancestry.Push($dir.FullName); if ($dir.FullName -ieq $target) { break }
            }
            while ($ancestry.Count) {
                $folder=$ancestry.Pop(); $handle=[SetupFileSystem]::OpenMutableDirectory($folder); $held.Add($handle); $dirs.Add($folder,$handle)
            }
            if (-not [SetupFileSystem]::Exists($path)) { continue }
            $file = Open-PackageMember $path $member.Hash; $held.Add($file)
            if ([IO.Path]::GetDirectoryName($member.Path) -ceq [IO.Path]::GetDirectoryName('@UNINSTALL@')) { $support.Add($file) }
            elseif ($member.Path -ceq '@HOST@') { $files.Insert(0,$file) }
            else { $files.Add($file) }
        }
        foreach ($file in $files) { $file.Delete() }
        # Refuse finalization while a declared runtime member or an unremovable support file remains.
        foreach ($file in $files) { if ([SetupFileSystem]::Exists($file.Path)) { throw ([Massdex.SyncShark.SetupMessages]::Text('uninstall.remains',[object[]]@($file.Path))) } }
        foreach ($file in $support) {
            if ([IO.File]::GetAttributes($file.Path) -band [IO.FileAttributes]::ReadOnly) { throw ([Massdex.SyncShark.SetupMessages]::Text('uninstall.readonly',[object[]]@($file.Path))) }
        }
        $restartPath = Join-Path $Root 'setup.restart'
        if ([SetupFileSystem]::Exists($restartPath)) {
            # Only setup's own intent is removed: it is always empty. Any other file at that name stays.
            $intent = [SetupFileSystem]::OpenMutableFile($restartPath)
            try { if ($intent.IsEmpty()) { $intent.Delete() } } finally { $intent.Dispose() }
        }
        & $Unregister $version
        foreach ($file in $support) { $file.Delete() }
        foreach ($folder in @($dirs.Keys | Sort-Object Length -Descending)) {
            # Foreign contents keep the directory. Deletion itself is handle-bound and non-recursive.
            try { $dirs[$folder].Delete() } catch {
                $errorCause = $_.Exception.GetBaseException()
                if ($errorCause -isnot [ComponentModel.Win32Exception] -or $errorCause.NativeErrorCode -ne 145) { throw }
            }
        }
    } finally {
        foreach ($item in $held) { $item.Dispose() }; $sha.Dispose()
    }
}

$script:StopPackageHost = {
    param($verifiedCli)
    & $verifiedCli ('@HOSTSTOP@'.Split(' '))
    if ($LASTEXITCODE -ne 0) { throw ([Massdex.SyncShark.SetupMessages]::Text('host.stop',[object[]]@())) }
}

if ($MyInvocation.InvocationName -ne '.') {
    $root = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) '@PRODUCT@'
    $activeRoot = Join-Path $root 'app'
    Import-Module (Join-Path $activeRoot '@REGISTRATION@') -Force
    $sources = @('SetupFileSystem.cs','SetupMessages.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
    Add-Type -Path $sources -ReferencedAssemblies ([System.Xml.XmlDocument].Assembly.Location)
    [Massdex.SyncShark.SetupMessages]::Load((Join-Path $PSScriptRoot 'setup-strings.xml'))
    Remove-SyncSharkPackage $root {
        param($v)
        Invoke-SyncSharkAppRegistration $v Remove -HostExecutable '@HOST@' -DesktopExecutable '@DESKTOP@' -ProductRoot $root -UninstallEntry '@UNINSTALL@'
        Invoke-SyncSharkAppRegistration $v VerifyAbsent -HostExecutable '@HOST@' -DesktopExecutable '@DESKTOP@' -ProductRoot $root -UninstallEntry '@UNINSTALL@'
    } $script:StopPackageHost
}
