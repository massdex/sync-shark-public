# Requires Windows PowerShell 5.1 (packaged setup and tests alike); no external tools.
param([string]$Payload, [switch]$FunctionsOnly)
$ErrorActionPreference = 'Stop'
$script:SetupHost = '@HOST@'
$script:SetupEngine = '@ENGINE@'
$script:SetupCli = '@CLI@'
$script:SetupLockFile = '@SETUPLOCK@'
$script:SetupUninstall = '@UNINSTALL@'
$script:SetupStatus = '@STATUS@'
$script:SetupHostStart = '@HOSTSTART@'
$script:SetupHostAbsent = '@HOSTABSENT@'
$script:SetupProgramFolder = '@PROGRAM@'
$script:SetupStagingFolder = '@STAGING@'
$script:SetupRestartFile = '@RESTART@'
if (-not ('SetupFileSystem' -as [type])) {
    Add-Type -Path @((Join-Path $PSScriptRoot '../core/SyncShark.Host/HostPipeAdmission.cs'), (Join-Path $PSScriptRoot 'SetupFileSystem.cs'), (Join-Path $PSScriptRoot 'SetupMessages.cs')) -ReferencedAssemblies ([System.Xml.XmlDocument].Assembly.Location)
}
[Massdex.SyncShark.SetupMessages]::Load((Join-Path $PSScriptRoot 'setup-strings.xml'))
Import-Module (Join-Path $PSScriptRoot 'SyncShark.Registration.psm1')
. (Join-Path $PSScriptRoot 'SetupBackup.ps1')
. (Join-Path $PSScriptRoot 'SetupApproval.ps1')

function Open-SetupDirectories([string]$Path, [switch]$Create) {
    $held = [SetupFileSystem]::OpenAncestry($Path, [bool]$Create)
    $held.Reverse()
    return ,$held
}

# InvalidDataException means the content is wrong; a file that cannot be read keeps its own error.
function New-SetupContentError([string]$Key, [object[]]$Values = @()) {
    return [IO.InvalidDataException]::new([Massdex.SyncShark.SetupMessages]::Text($Key, $Values))
}

function Get-SetupVersion([string]$Executable) {
    $parents = Open-SetupDirectories ([IO.Path]::GetDirectoryName($Executable))
    $file = $null
    try {
        $file = [SetupFileSystem]::OpenFile($Executable)
        $value = [Diagnostics.FileVersionInfo]::GetVersionInfo($Executable).ProductVersion
        if ($value -cnotmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(\+[a-fA-F0-9]{40})?$') {
            throw (New-SetupContentError 'version.invalid' $Executable)
        }
        return [version]($value.Split('+')[0])
    } finally {
        if ($file) { $file.Dispose() }
        foreach ($item in $parents) { $item.Dispose() }
    }
}

function Assert-SetupUpgrade([version]$Candidate, [version]$PreviousVersion) {
    if ($Candidate -le $PreviousVersion) {
        throw ([Massdex.SyncShark.SetupMessages]::Text('version.upgrade', [object[]]@()))
    }
}

# The signed archive is the one inventory: path below the root, starting with '\', to SHA-256; a folder's hash is empty.
function Read-SetupPackage([string]$Archive) {
    $package = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $package.Add('', '')
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    try {
        foreach ($entry in $zip.Entries) {
            if (-not $entry.Name) { continue }
            $path = '\' + $entry.FullName.Replace('/', '\')
            if ($package.ContainsKey($path)) { throw (New-SetupContentError 'manifest.duplicate') }
            $content = $entry.Open()
            try { $package.Add($path, [SetupFileSystem]::Hash($content)) } finally { $content.Dispose() }
            for ($parent = [IO.Path]::GetDirectoryName($path); $parent -ne '\'; $parent = [IO.Path]::GetDirectoryName($parent)) { $package[$parent] = '' }
        }
        return ,$package
    } finally { $zip.Dispose() }
}

# Opens and holds every object below the root and proves it is exactly the package: nothing changed, foreign or missing.
function Open-SetupTree([string]$Root, $Package) {
    $held = [Collections.Generic.List[object]]::new()
    $pending = [Collections.Generic.Queue[string]]::new()
    $pending.Enqueue('')
    try {
        while ($pending.Count) {
            $folder = $pending.Dequeue()
            $held.Add([SetupFileSystem]::OpenDirectory($Root + $folder))
            foreach ($entry in [IO.Directory]::GetFileSystemEntries($Root + $folder)) {
                $path = $entry.Substring($Root.Length)
                $isFolder = [bool]([IO.File]::GetAttributes($entry) -band [IO.FileAttributes]::Directory)
                if (-not $Package.ContainsKey($path) -or $isFolder -ne (-not $Package[$path])) { throw (New-SetupContentError 'recovery.foreign' $entry) }
                if ($isFolder) { $pending.Enqueue($path); continue }
                $file = [SetupFileSystem]::OpenFile($entry)
                $held.Add($file)
                if ($file.Hash() -cne $Package[$path]) { throw (New-SetupContentError 'recovery.changed' $entry) }
            }
        }
        # Every held object is one distinct package entry, so equal counts leave none missing.
        if ($held.Count -ne $Package.Count) {
            throw (New-SetupContentError 'payload.missing' (@($Package.Keys | Where-Object { -not [SetupFileSystem]::Exists($Root + $_) }) -join ', '))
        }
        return ,$held
    } catch { foreach ($item in $held) { $item.Dispose() }; throw }
}

# Creates the folder only. Earlier attempts' preparations belong to nobody we can identify; never enumerate them for cleanup.
function New-SetupStagingFolder([string]$Root) {
    [IO.Directory]::CreateDirectory((Join-Path $Root $script:SetupStagingFolder)) | Out-Null
}

# What the folder's built uninstaller lists as its own members, and the uninstaller itself, for which it holds no hash.
function Read-SetupPredecessor([string]$Folder) {
    $record = Join-Path $Folder $script:SetupUninstall
    if (-not [SetupFileSystem]::Exists($record)) { return }
    # Hold the record against writers while its bytes are read.
    $reader = [SetupFileSystem]::OpenFile($record)
    try { $bytes = [IO.File]::ReadAllBytes($record); $hash = $reader.Hash() } finally { $reader.Dispose() }
    $ast = [Management.Automation.Language.Parser]::ParseInput([Text.Encoding]::UTF8.GetString($bytes), [ref]$null, [ref]$null)
    $assignment = $ast.Find({ param($node) $node -is [Management.Automation.Language.AssignmentStatementAst] -and "$($node.Left)" -ceq '$script:PackageMembers' }, $false)
    if ($assignment.Right.Expression -isnot [Management.Automation.Language.StringConstantExpressionAst]) { return }
    $members = ConvertFrom-Json ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($assignment.Right.Expression.Value)))
    [pscustomobject]@{ Members = @($members); Record = [pscustomobject]@{ Path = $script:SetupUninstall; Hash = $hash } }
}

# Best effort: delete only listed members whose bytes still match. Anything unlisted, changed or unremovable stays with a
# warning. The record goes last, and only when every member it lists was found unchanged.
function Remove-SetupMembers([string]$Folder, $Members, $Record) {
    try {
        Remove-SyncSharkMembers $Folder $Members $Record
    } catch { Write-Warning $_.Exception.Message }
    # Warning only: an unreadable residue never blocks registration or restart.
    $kept = try { [SetupFileSystem]::Exists($Folder) } catch { $true }
    if ($kept) { Write-Warning ([Massdex.SyncShark.SetupMessages]::Text('preparation.retained', [object[]]@($Folder))) }
}

# The caller owns the first host pipe through registration. No store is opened before that reservation.
function Open-SetupHostReservation {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { return [HostPipeAdmission]::Listen("HostServer.$script:SetupHost.$($id.User.Value)",$true) } finally { $id.Dispose() }
}

# False for a silent run: nobody could answer a dialog or read one.
function Test-SetupInteractive {
    return [Environment]::UserInteractive -and [Environment]::GetCommandLineArgs() -notcontains '-NonInteractive' -and
        -not ([Console]::IsInputRedirected -or [Console]::IsOutputRedirected -or [Console]::IsErrorRedirected)
}

function Show-SetupMessage([string]$Text, [string]$Buttons, [string]$Icon) {
    Add-Type -AssemblyName System.Windows.Forms
    return [Windows.Forms.MessageBox]::Show($Text, '@TITLE@', $Buttons, $Icon)
}

function Confirm-SetupClaimRetry {
    return (Test-SetupInteractive) -and (Show-SetupMessage ([Massdex.SyncShark.SetupMessages]::Text('claim.busy')) 'RetryCancel' 'Warning') -eq 'Retry'
}

function Invoke-SetupRetry([int]$Code, [scriptblock]$Try) {
    while ($true) {
        try { return (& $Try) }
        catch [ComponentModel.Win32Exception] {
            if ($_.Exception.GetBaseException().NativeErrorCode -ne $Code -or -not (Confirm-SetupClaimRetry)) { throw }
        }
    }
}

function Open-SetupInstallClaim([string]$Path) {
    Invoke-SetupRetry ([SetupFileSystem]::SharingViolation) { [SetupFileSystem]::OpenClaim($Path) }
}

# Holds the installed program when it is already exactly this package. An incomplete or altered copy is nothing here and is
# replaced; a program whose version cannot be read stops setup, because it could be newer.
function Open-SetupInstalledTree([string]$Destination, [version]$Version, $Package) {
    $executable = Join-Path $Destination $script:SetupHost
    if (-not [SetupFileSystem]::Exists($executable)) { return }
    $installed = Get-SetupVersion $executable
    if ($installed -eq $Version) { try { return ,(Open-SetupTree $Destination $Package) } catch [IO.InvalidDataException] { return } }
    Assert-SetupUpgrade $Version $installed
}

function Stop-SetupPredecessor([string]$Root, [string]$Stage, [string]$Predecessor, [scriptblock]$Stop) {
    $restart = $null
    try {
        $restartPath = Join-Path $Root $script:SetupRestartFile
        # Setup creates its restart intent empty and never writes it; any other file at that name is not setup's.
        $foreignRestart = $false
        if ([SetupFileSystem]::Exists($restartPath)) {
            $restart = [SetupFileSystem]::OpenClaim($restartPath)
            if (-not $restart.IsEmpty()) { $restart.Dispose(); $restart = $null; $foreignRestart = $true }
        }
        if ($Predecessor -and $Stop) {
            & (Join-Path $Stage $script:SetupCli) ($script:SetupStatus.Split(' ')) | Out-Null
            if ($LASTEXITCODE -notin 0, [int]$script:SetupHostAbsent) { throw ([Massdex.SyncShark.SetupMessages]::Text('host.status', [object[]]@($LASTEXITCODE))) }
            if ($LASTEXITCODE -eq 0 -and -not $restart) {
                # Without a durable intent a failed registration would leave the host stopped for good.
                if ($foreignRestart) { throw ([Massdex.SyncShark.SetupMessages]::Text('host.marker', [object[]]@($restartPath))) }
                $restart = [SetupFileSystem]::OpenClaim($restartPath)
            }
            $null = & $Stop $Stage $Predecessor
        }
        return $restart
    } catch {
        if ($restart) { $restart.Dispose() }
        throw
    }
}

function Move-SetupFolder([string]$From, [string]$To) {
    $folder = [SetupFileSystem]::OpenMutableDirectory($From)
    try {
        # The folder stays open while setup asks, so Retry moves this folder and no other.
        Invoke-SetupRetry ([SetupFileSystem]::AccessDenied) { $folder.Rename($To) }
    } finally { $folder.Dispose() }
}

# Windows renames a folder only while nothing below it is open, so the moved program is proven again before it counts.
function Publish-SetupTree([string]$Stage, [string]$Destination, $Package, [string]$Retired) {
    if ($Retired) { Move-SetupFolder $Destination $Retired }
    try {
        Move-SetupFolder $Stage $Destination
        try { return ,(Open-SetupTree $Destination $Package) }
        catch { Move-SetupFolder $Destination $Stage; throw }
    } catch {
        if ($Retired) { Move-SetupFolder $Retired $Destination }
        throw
    }
}

function Install-SetupStage([string]$Stage, $Package, [string]$Root, $Product, [scriptblock]$Register, [scriptblock]$Stop, [scriptblock]$ValidatePackage) {
    $destination = Join-Path $Root $script:SetupProgramFolder
    $verified = $published = $reservation = $restart = $backup = $retired = $predecessor = $null
    try {
        $verified = Open-SetupTree $Stage $Package
        $version = Get-SetupVersion (Join-Path $Stage $script:SetupHost)
        $firstInstall = -not [SetupFileSystem]::Exists($destination)
        if (-not $firstInstall) {
            $published = Open-SetupInstalledTree $destination $version $Package
            if (-not $published) { $predecessor = $destination; $retired = $Stage + '.retired' }
        }
        $explorer = if ($ValidatePackage) { & $ValidatePackage $(if ($published) { $destination } else { $Stage }) $version $firstInstall }
        $restart = Stop-SetupPredecessor $Root $Stage $predecessor $Stop
        if (-not $published) {
            if ($Stop) {
                $reservation = Open-SetupHostReservation
                $backup = Backup-SetupDatabase $Root $version
            }
            foreach ($item in $verified) { $item.Dispose() }
            $published = Publish-SetupTree $Stage $destination $Package $retired
        }
        try { if ($Register) { & $Register $version $explorer } }
        finally {
            if ($retired) {
                $own = try { Read-SetupPredecessor $retired } catch { Write-Warning $_.Exception.Message }
                Remove-SetupMembers $retired $own.Members $own.Record
            }
        }
        if ($reservation) { $reservation.Dispose() }
        if ($restart) {
            & (Join-Path $destination $script:SetupCli) ($script:SetupHostStart.Split(' ')) | Out-Null
            if ($LASTEXITCODE -ne 0) { throw ([Massdex.SyncShark.SetupMessages]::Text('host.restart', [object[]]@($version, $LASTEXITCODE))) }
            $null = $restart.DeleteIfEmpty()
        }
        if ($backup) { Remove-SetupOldBackups $Product $backup }
        return $version
    } finally {
        foreach ($item in @($verified) + @($published) + @($reservation, $restart)) { if ($item) { $item.Dispose() } }
    }
}

function Invoke-SetupInstall([string]$Archive, [string]$Root, [scriptblock]$Register, [scriptblock]$Stop, [scriptblock]$ValidatePackage) {
    $Root = [IO.Path]::GetFullPath($Root)
    $parents = Open-SetupDirectories $Root -Create
    $product = $parents[0]; $claim = $null
    try {
        $claim = Open-SetupInstallClaim (Join-Path $Root $script:SetupLockFile)
        New-SetupStagingFolder $Root
        $staging = Join-Path $Root $script:SetupStagingFolder
        $parents.Insert(0, [SetupFileSystem]::OpenDirectory($staging))
        $package = Read-SetupPackage $Archive
        $stage = Join-Path $staging ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $stage -ErrorAction Stop | Out-Null
        try {
            Expand-Archive -LiteralPath $Archive -DestinationPath $stage
            return Install-SetupStage $stage $package $Root $product $Register $Stop $ValidatePackage
        } finally {
            # Still here after a refusal, or when this version was already installed.
            if ([SetupFileSystem]::Exists($stage)) {
                Remove-SetupMembers $stage @($package.GetEnumerator() | Where-Object Value | ForEach-Object { [pscustomobject]@{ Path = $_.Key; Hash = $_.Value } })
            }
        }
    } finally {
        foreach ($item in @($claim) + $parents.ToArray()) { if ($item) { $item.Dispose() } }
    }
}

# Registers the installed program for this user. Runs once it is in place.
$script:RegisterProgram = {
    param($version, $explorer)
    $entry = @{ DesktopExecutable = '@DESKTOP@'; ProductRoot = $Root; UninstallEntry = $script:SetupUninstall }
    Import-Module (Join-Path (Join-Path $Root $script:SetupProgramFolder) '@REGISTRATION@') -Force
    Invoke-SyncSharkAppRegistration $version Register @entry -Candidate $explorer
    Invoke-SyncSharkAppRegistration $version Verify @entry -Candidate $explorer
}

$script:StopProgram = {
    param($candidate, $predecessor)
    . (Join-Path $candidate $script:SetupUninstall)
    $path = Join-Path $predecessor '@DESKTOP@'
    if ([SetupFileSystem]::Exists($path)) {
        $desktop = [SetupFileSystem]::OpenFile($path)
        try { Stop-PackageDesktop $desktop } finally { $desktop.Dispose() }
    }
    & $script:StopPackageHost (Join-Path $candidate $script:SetupCli)
}

$script:ReadExplorerPackage = {
    param($source, $version, $firstInstall)
    Import-Module (Join-Path $source '@REGISTRATION@') -Force
    if ($firstInstall -and (Test-SetupInteractive)) { Request-SetupApproval @(Get-SyncSharkUntrustedCertificates $source $script:SetupHost) }
    Read-SyncSharkSetupPackage $source $version
}

# Installs for the current user and returns the exit code. The console closes with setup, so an interactive user gets the
# error, or the warnings of a finished installation, in a dialog as well; a clean installation shows none.
function Invoke-SetupProgram([string]$Archive) {
    $warnings = [Collections.Generic.List[string]]::new()
    try {
        $root = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) '@PRODUCT@'
        $folder = Join-Path $root $script:SetupProgramFolder; $existed = [SetupFileSystem]::Exists($folder)
        $version = & {
            Invoke-SetupInstall $Archive $root $script:RegisterProgram $script:StopProgram $script:ReadExplorerPackage
            # After setup let go of its claim, so that the program finds the host instead of an update in progress.
            # Warning only: the installation is already complete.
            if ($existed) { try { Start-Process (Join-Path $folder '@DESKTOP@') -WorkingDirectory $folder } catch { Write-Warning $_.Exception.Message } }
        } 3>&1 | ForEach-Object {
            if ($_ -is [Management.Automation.WarningRecord]) { $warnings.Add($_.Message); Write-Warning $_.Message } else { $_ }
        }
        $result = [Massdex.SyncShark.SetupMessages]::Text('install.success', [object[]]@($version))
        [Console]::Out.WriteLine($result)
        if ($warnings.Count -and (Test-SetupInteractive)) { $null = Show-SetupMessage ((@($result) + $warnings) -join "`n`n") 'OK' 'Warning' }
        return 0
    } catch {
        [Console]::Error.WriteLine($_)
        if (Test-SetupInteractive) { $null = Show-SetupMessage ((@("$_") + $warnings) -join "`n`n") 'OK' 'Error' }
        return 1
    }
}

if (-not $FunctionsOnly) { exit (Invoke-SetupProgram $Payload) }
