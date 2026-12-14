# Requires Windows. The packaged setup runs it under Windows PowerShell 5.1; tests dot-source it under PowerShell 7; no external tools.
param([string]$Payload, [switch]$FunctionsOnly)
$ErrorActionPreference = 'Stop'
$script:SetupHost = '@HOST@'
$script:SetupEngine = '@ENGINE@'
$script:SetupCli = '@CLI@'
$script:SetupLockFile = '@SETUPLOCK@'
$script:SetupLayout = '@LAYOUT@'
$script:SetupUninstall = '@UNINSTALL@'
$script:SetupStatus = '@STATUS@'
$script:SetupHostStart = '@HOSTSTART@'
$script:SetupHostAbsent = '@HOSTABSENT@'
if (-not ('SetupFileSystem' -as [type])) {
    Add-Type -Path @((Join-Path $PSScriptRoot '../core/SyncShark.Host/HostPipeAdmission.cs'), (Join-Path $PSScriptRoot 'SetupFileSystem.cs'), (Join-Path $PSScriptRoot 'SetupMessages.cs')) -ReferencedAssemblies ([System.Xml.XmlDocument].Assembly.Location)
}
[Massdex.SyncShark.SetupMessages]::Load((Join-Path $PSScriptRoot 'setup-strings.xml'))

function Open-SetupDirectories([string]$Path, [switch]$Create) {
    $held = [SetupFileSystem]::OpenAncestry($Path, [bool]$Create)
    $held.Reverse()
    return ,$held
}

function Get-SetupVersion([string]$Executable) {
    $parents = Open-SetupDirectories ([IO.Path]::GetDirectoryName($Executable))
    $file = $null
    try {
        $file = [SetupFileSystem]::OpenFile($Executable)
        $value = [Diagnostics.FileVersionInfo]::GetVersionInfo($Executable).ProductVersion
        if ($value -cnotmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(\+[a-fA-F0-9]{40})?$') {
            throw ([Massdex.SyncShark.SetupMessages]::Text('version.invalid', [object[]]@($Executable)))
        }
        return [version]($value.Split('+')[0])
    } finally {
        if ($file) { $file.Dispose() }
        foreach ($item in $parents) { $item.Dispose() }
    }
}

function Get-SetupLegacyVersion([string]$PreviousTarget) {
    $hostPath = Join-Path $PreviousTarget $script:SetupHost
    if (-not [SetupFileSystem]::Exists($hostPath)) { $hostPath = Join-Path $PreviousTarget 'SyncShark.exe' }
    Get-SetupVersion $hostPath
}

function Assert-SetupUpgrade([version]$Candidate, [version]$PreviousVersion) {
    if ($Candidate -le $PreviousVersion) {
        throw ([Massdex.SyncShark.SetupMessages]::Text('version.upgrade', [object[]]@()))
    }
}

function Get-SetupTree([string]$Root) {
    $result = [Collections.Generic.List[object]]::new()
    $pending = [Collections.Generic.Queue[string]]::new()
    $pending.Enqueue($Root)
    $directories = [Collections.Generic.List[IDisposable]]::new()
    try {
        while ($pending.Count) {
            $directory = $pending.Dequeue()
            $held = [SetupFileSystem]::OpenDirectory($directory)
            $directories.Add($held)
            $result.Add([pscustomobject]@{ Path = $directory.Substring($Root.Length); Directory = $true; Identity = $held.Identity; Hash = $null })
            foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($directory)) {
                if ([IO.File]::GetAttributes($entry) -band [IO.FileAttributes]::Directory) { $pending.Enqueue($entry); continue }
                $file = [SetupFileSystem]::OpenFile($entry)
                try { $result.Add([pscustomobject]@{ Path = $entry.Substring($Root.Length); Directory = $false; Identity = $file.Identity; Hash = $file.Hash() }) }
                finally { $file.Dispose() }
            }
        }
        return ,$result.ToArray()
    } finally { foreach ($held in $directories) { $held.Dispose() } }
}

function Assert-SetupChildren([string]$Root, $Manifest) {
    $known = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($entry in $Manifest) {
        if (-not $known.Add($Root + $entry.Path)) { throw ([Massdex.SyncShark.SetupMessages]::Text('manifest.duplicate', [object[]]@())) }
    }
    # The held objects cannot be replaced or rewritten; newly added children are never deleted.
    foreach ($entry in $Manifest) {
        if (-not $entry.Directory) { continue }
        foreach ($actual in [IO.Directory]::EnumerateFileSystemEntries($Root + $entry.Path)) {
            if (-not $known.Contains($actual)) { throw ([Massdex.SyncShark.SetupMessages]::Text('recovery.foreign', [object[]]@($actual))) }
        }
    }
}

function Open-SetupTree([string]$Root, $Manifest) {
    $held = [Collections.Generic.List[object]]::new()
    try {
        foreach ($entry in $Manifest) {
            if ($entry.Path -and ($entry.Path -notmatch '^\\' -or $entry.Path -match '(^|[\\/])\.\.([\\/]|$)')) { throw ([Massdex.SyncShark.SetupMessages]::Text('manifest.invalid', [object[]]@())) }
            $path = $Root + $entry.Path
            if (-not ([SetupFileSystem]::Exists($path))) {
                throw ([Massdex.SyncShark.SetupMessages]::Text('payload.missing', [object[]]@($path)))
            }
            $item = if ($entry.Directory) {
                [SetupFileSystem]::OpenDirectory($path)
            } else {
                [SetupFileSystem]::OpenFile($path)
            }
            $held.Add($item)
            if ($item.Identity -cne $entry.Identity -or (-not $entry.Directory -and $item.Hash() -cne $entry.Hash)) {
                throw ([Massdex.SyncShark.SetupMessages]::Text('recovery.changed', [object[]]@($path)))
            }
        }
        Assert-SetupChildren $Root $Manifest
        return ,$held
    } catch { foreach ($item in $held) { $item.Dispose() }; throw }
}

# Earlier unproved preparations belong to nobody we can identify. Never enumerate them for cleanup.
function Clear-SetupPreparation([string]$Root) {
    [IO.Directory]::CreateDirectory((Join-Path $Root '.staging')) | Out-Null
}

# Best effort after publication: delete only listed members whose hashes still match; anything unlisted, changed or
# unremovable stays in the folder with a warning. The retired predecessor is listed by its built uninstaller; a
# same-version retry's unused stage passes the inventory already checked against the signed archive as $Inventory.
function Remove-SetupPredecessor([string]$Folder, $Inventory) {
    $held = [Collections.Generic.List[object]]::new(); $files = [Collections.Generic.List[object]]::new()
    $dirs = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $members = @(); $unproved = $false; $source = $null
        $record = Join-Path $Folder $script:SetupUninstall
        if ($Inventory) { $members = @($Inventory | Where-Object { -not $_.Directory } | ForEach-Object { [pscustomobject]@{ Path = $_.Path; Hash = $_.Hash } }) }
        elseif ([SetupFileSystem]::Exists($record)) {
            # Hold the record against writers while its bytes are read.
            $reader = [SetupFileSystem]::OpenFile($record)
            try {
                $bytes = [IO.File]::ReadAllBytes($record)
                if ($reader.Hash() -cne [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','')) {
                    throw ([Massdex.SyncShark.SetupMessages]::Text('recovery.changed',[object[]]@($record)))
                }
            } finally { $reader.Dispose() }
            $ast = [Management.Automation.Language.Parser]::ParseInput([Text.Encoding]::UTF8.GetString($bytes),[ref]$null,[ref]$null)
            $assignment = $ast.Find({ param($node) $node -is [Management.Automation.Language.AssignmentStatementAst] -and "$($node.Left)" -ceq '$script:PackageMembers' }, $false)
            if ($assignment.Right.Expression -is [Management.Automation.Language.StringConstantExpressionAst]) {
                $listed = ConvertFrom-Json ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($assignment.Right.Expression.Value)))
                $members = @($listed)
            }
        }
        # The uninstaller holds no hash for itself; it goes only when every member it lists was proven and removed.
        foreach ($member in @($members) + @($(if ($members.Count -and -not $Inventory) { [pscustomobject]@{ Path = $script:SetupUninstall; Hash = $null } }))) {
            $path = [IO.Path]::GetFullPath((Join-Path $Folder $member.Path))
            if (-not $path.StartsWith(($Folder + [IO.Path]::DirectorySeparatorChar),[StringComparison]::OrdinalIgnoreCase)) { throw ([Massdex.SyncShark.SetupMessages]::Text('manifest.invalid',[object[]]@())) }
            # A listed file that is gone is not proven removed by setup, so the uninstaller is kept.
            if (-not [SetupFileSystem]::Exists($path)) { $unproved = $true; continue }
            for ($dir = [IO.Path]::GetDirectoryName($path); -not $dirs.ContainsKey($dir); $dir = [IO.Path]::GetDirectoryName($dir)) {
                $handle = [SetupFileSystem]::OpenMutableDirectory($dir); $held.Add($handle); $dirs.Add($dir,$handle)
                if ($dir -ieq $Folder) { break }
            }
            $file = [SetupFileSystem]::OpenMutableFile($path); $held.Add($file)
            if ($null -eq $member.Hash) { $source = $file }
            elseif ($file.Hash() -ceq $member.Hash) { $files.Add($file) } else { $unproved = $true }
        }
        foreach ($file in $files) { $file.Delete() }
        if ($source -and -not $unproved -and $source.Hash() -ceq [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','')) { $source.Delete() }
        foreach ($dir in @($dirs.Keys | Sort-Object Length -Descending)) {
            # Foreign contents keep the directory. Deletion itself is handle-bound and non-recursive.
            try { $dirs[$dir].Delete() } catch {
                $errorCause = $_.Exception.GetBaseException()
                if ($errorCause -isnot [ComponentModel.Win32Exception] -or $errorCause.NativeErrorCode -ne 145) { throw }
            }
        }
    } catch { Write-Warning $_.Exception.Message }
    finally { foreach ($item in $held) { $item.Dispose() }; $sha.Dispose() }
    # Warning only: an unreadable residue never blocks registration or restart.
    $kept = try { [SetupFileSystem]::Exists($Folder) } catch { $true }
    if ($kept) { Write-Warning ([Massdex.SyncShark.SetupMessages]::Text('preparation.retained',[object[]]@($Folder))) }
}

# Compare the observed, no-follow tree to the signed setup's layout and archive bytes, never to itself.
function Assert-SetupPayload($Tree, [string]$Archive) {
    $files = [string[]](ConvertFrom-Json ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($script:SetupLayout))))
    $expected = [Collections.Generic.HashSet[string]]::new($files,[StringComparer]::Ordinal)
    $directories = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    [void]$directories.Add('')
    foreach ($name in $files) {
        for ($parent=[IO.Path]::GetDirectoryName($name); $parent; $parent=[IO.Path]::GetDirectoryName($parent)) { [void]$directories.Add($parent.Replace('\','/')) }
    }
    $observed = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($item in $Tree) {
        $name = $item.Path.TrimStart('\').Replace('\','/')
        if ($item.Directory) { if ($directories.Remove($name)) { continue } }
        elseif ($expected.Remove($name)) { $observed.Add($name,$item.Hash); continue }
        throw ([Massdex.SyncShark.SetupMessages]::Text('recovery.foreign',[object[]]@($name)))
    }
    if ($expected.Count) { throw ([Massdex.SyncShark.SetupMessages]::Text('payload.missing',[object[]]@(($expected -join ', ')))) }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip=[IO.Compression.ZipFile]::OpenRead($Archive); $sha=[Security.Cryptography.SHA256]::Create()
    try {
        foreach ($entry in $zip.Entries) {
            if (-not $entry.Name) { continue }
            $name=$entry.FullName.Replace('\','/'); $inputStream=$entry.Open()
            try { $hash=[BitConverter]::ToString($sha.ComputeHash($inputStream)).Replace('-','') } finally { $inputStream.Dispose() }
            if (-not $observed.ContainsKey($name) -or $hash -cne $observed[$name]) { throw ([Massdex.SyncShark.SetupMessages]::Text('recovery.changed',[object[]]@($name))) }
            [void]$observed.Remove($name)
        }
        if ($observed.Count) { throw ([Massdex.SyncShark.SetupMessages]::Text('manifest.invalid',[object[]]@())) }
    } finally { $sha.Dispose(); $zip.Dispose() }
}

# The caller owns the first host pipe through registration. No store is opened before that reservation.
function Open-SetupHostReservation {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { return [HostPipeAdmission]::Listen("HostServer.$script:SetupHost.$($id.User.Value)",$true) } finally { $id.Dispose() }
}

$script:SetupDatabaseName = 'core-v[0-9]+\.db'
$script:SetupDatabaseSuffixes = '', '-wal','-shm','-journal'
$script:SetupBackupTime = 'yyyyMMddTHHmmssfffffffZ'
function Backup-SetupDatabase([string]$Root,[version]$Version) {
    $engine = Join-Path $Root $script:SetupEngine
    if (-not [SetupFileSystem]::Exists($engine)) { return }
    $held = Open-SetupDirectories $engine
    try {
        $databases = @([IO.Directory]::EnumerateFiles($engine,'core-v*.db') | Where-Object { [IO.Path]::GetFileName($_) -cmatch "^$script:SetupDatabaseName\z" })
        if (!$databases.Count) { return }
        $backups = Join-Path $Root 'backups'; $backupParents = Open-SetupDirectories $backups -Create
        try {
            $backup = Join-Path $backups ("update-$Version-" + [datetime]::UtcNow.ToString($script:SetupBackupTime,[cultureinfo]::InvariantCulture))
            New-Item -ItemType Directory -Path $backup -ErrorAction Stop | Out-Null
            $folder = [SetupFileSystem]::OpenDirectory($backup)
            try {
                foreach ($db in $databases) { foreach ($suffix in $script:SetupDatabaseSuffixes) {
                    $path = $db + $suffix
                    if ($suffix -and -not [SetupFileSystem]::Exists($path)) { continue }
                    $source = [SetupFileSystem]::OpenFile($path)
                    try {
                        $target = Join-Path $backup ([IO.Path]::GetFileName($path)); [IO.File]::Copy($path,$target)
                        $copy = [SetupFileSystem]::OpenFile($target)
                        try { if ($source.Hash() -cne $copy.Hash()) { throw ([Massdex.SyncShark.SetupMessages]::Text('recovery.changed',[object[]]@($target))) } } finally { $copy.Dispose() }
                    } finally { $source.Dispose() }
                } }
                return $backup
            } finally { $folder.Dispose() }
        } finally { foreach ($item in $backupParents) { $item.Dispose() } }
    } finally { foreach ($item in $held) { $item.Dispose() } }
}

function Remove-SetupOldBackups($Product, [string]$Keeper) {
    # An ancestor can become a junction while held. Prove every open against its held parent.
    $childPath = { param($ParentPath,$Child,$Name)
        $actual = $Child.GetFinalPath()
        if (-not [string]::Equals($actual, ($ParentPath + '\' + $Name), [StringComparison]::Ordinal)) {
            throw ([Massdex.SyncShark.SetupMessages]::Text('recovery.changed',[object[]]@($Child.Path)))
        }
        return $actual
    }
    $warn = { param($Path,$Failure) Write-Warning ([Massdex.SyncShark.SetupMessages]::Text('backup.retained',[object[]]@($Path,$Failure.Exception.GetBaseException().Message))) }
    $root = $kept = $null
    try {
        $backups = [IO.Path]::GetDirectoryName($Keeper); $keepName = [IO.Path]::GetFileName($Keeper)
        $root = [SetupFileSystem]::OpenDirectory($backups)
        $rootPath = & $childPath $Product.GetFinalPath() $root ([IO.Path]::GetFileName($backups))
        $kept = [SetupFileSystem]::OpenDirectory($Keeper)
        $null = & $childPath $rootPath $kept $keepName
        $memberPattern = "^$script:SetupDatabaseName($($script:SetupDatabaseSuffixes -join '|'))\z"
        $stamp = [datetime]::MinValue
        foreach ($folder in [IO.Directory]::EnumerateDirectories($backups)) {
            $name = [IO.Path]::GetFileName($folder)
            if ($name -ieq $keepName -or $name -cnotmatch '^update-[0-9]+\.[0-9]+\.[0-9]+-([0-9]+T[0-9]+Z)\z' -or
                -not [datetime]::TryParseExact($Matches[1],$script:SetupBackupTime,[cultureinfo]::InvariantCulture,[Globalization.DateTimeStyles]::None,[ref]$stamp)) { continue }
            $candidate = $null; $files = [Collections.Generic.List[object]]::new()
            try {
                $candidate = [SetupFileSystem]::OpenMutableDirectory($folder)
                $candidatePath = & $childPath $rootPath $candidate $name
                foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($folder)) {
                    $leaf = [IO.Path]::GetFileName($entry)
                    if ($leaf -cnotmatch $memberPattern) { throw ([Massdex.SyncShark.SetupMessages]::Text('recovery.foreign',[object[]]@($entry))) }
                    $file = [SetupFileSystem]::OpenMutableFile($entry); $files.Add($file)
                    $null = & $childPath $candidatePath $file $leaf
                }
                foreach ($file in $files) { $file.Delete() }
                $candidate.Verify(); $candidate.Delete()
            } catch { & $warn $folder $_ }
            finally {
                foreach ($file in $files) { $file.Dispose() }
                if ($candidate) { $candidate.Dispose() }
            }
        }
    } catch { & $warn $Keeper $_ }
    finally { if ($kept) { $kept.Dispose() }; if ($root) { $root.Dispose() } }
}

function Confirm-SetupClaimRetry {
    if (-not [Environment]::UserInteractive -or [Environment]::GetCommandLineArgs() -contains '-NonInteractive' -or [Console]::IsInputRedirected -or [Console]::IsOutputRedirected -or [Console]::IsErrorRedirected) { return $false }
    Add-Type -AssemblyName System.Windows.Forms
    return [Windows.Forms.MessageBox]::Show([Massdex.SyncShark.SetupMessages]::Text('claim.busy'), '@PRODUCT@', 'RetryCancel', 'Warning') -eq 'Retry'
}

function Open-SetupInstallClaim([string]$Path) {
    while ($true) {
        try { return [SetupFileSystem]::OpenClaim($Path) }
        catch [ComponentModel.Win32Exception] {
            if ($_.Exception.GetBaseException().NativeErrorCode -ne 32 -or -not (Confirm-SetupClaimRetry)) { throw }
        }
    }
}

function Get-SetupStageVersion($stage, $expected) {
    $versionHandle = [SetupFileSystem]::OpenFile((Join-Path $stage $script:SetupHost))
    try {
        $hostEntry = @($expected | Where-Object Path -ceq ([IO.Path]::DirectorySeparatorChar + $script:SetupHost))
        if ($hostEntry.Count -ne 1 -or $versionHandle.Hash() -cne $hostEntry[0].Hash) { throw ([Massdex.SyncShark.SetupMessages]::Text('manifest.invalid',[object[]]@())) }
        return Get-SetupVersion (Join-Path $stage $script:SetupHost)
    } finally { $versionHandle.Dispose() }
}

function Open-SetupInstalledTree($destination, $version, $Archive) {
    $installedVersion = $null
    try {
        $installedVersion = Get-SetupVersion (Join-Path $destination $script:SetupHost)
        if ($installedVersion -eq $version) {
            $observed = Get-SetupTree $destination
            Assert-SetupPayload $observed $Archive
            return ,(Open-SetupTree $destination $observed)
        }
    } catch {
        # Retire an incomplete copy instead of requiring manual recovery.
        Write-Warning $_.Exception.Message
    }
    if ($installedVersion -and $installedVersion -ne $version) { Assert-SetupUpgrade $version $installedVersion }
}

function Stop-SetupPredecessors($Root, $stage, $obsolete, $Stop) {
    $restart = $null
    try {
        $restartPath = Join-Path $Root 'setup.restart'
        # Setup creates its restart intent empty and never writes it; any other file at that name is not setup's.
        $foreignRestart = $false
        if ([SetupFileSystem]::Exists($restartPath)) {
            $restart = [SetupFileSystem]::OpenClaim($restartPath)
            if (-not $restart.IsEmpty()) { $restart.Dispose(); $restart = $null; $foreignRestart = $true }
        }
        if ($obsolete.Count -and $Stop) {
            $cli = Join-Path $stage $script:SetupCli
            & $cli ($script:SetupStatus.Split(' ')) | Out-Null
            if ($LASTEXITCODE -notin 0,[int]$script:SetupHostAbsent) { throw ([Massdex.SyncShark.SetupMessages]::Text('host.status',[object[]]@($LASTEXITCODE))) }
            if ($LASTEXITCODE -eq 0 -and -not $restart) {
                # Without a durable intent a failed registration would leave the host stopped for good.
                if ($foreignRestart) { throw ([Massdex.SyncShark.SetupMessages]::Text('host.marker',[object[]]@($restartPath))) }
                $restart = [SetupFileSystem]::OpenClaim($restartPath)
            }
            $null = & $Stop $stage $obsolete
        }
        return $restart
    } catch {
        if ($restart) { $restart.Dispose() }
        throw
    }
}

function Publish-SetupTree($stage, $destination, $expected, $retired) {
    $published = $null
    try {
        New-Item -ItemType Directory -Path $destination -ErrorAction Stop | Out-Null
        $published = [Collections.Generic.List[object]]::new()
        foreach ($entry in $expected) {
            $path = $destination + $entry.Path
            if ($entry.Directory) {
                if ($entry.Path) { New-Item -ItemType Directory -Path $path -ErrorAction Stop | Out-Null }
                $published.Add([SetupFileSystem]::OpenDirectory($path))
            } else {
                [IO.File]::Copy(($stage + $entry.Path),$path)
                $member = [SetupFileSystem]::OpenFile($path); $published.Add($member)
                if ($member.Hash() -cne $entry.Hash) { throw ([Massdex.SyncShark.SetupMessages]::Text('recovery.changed',[object[]]@($path))) }
            }
        }
        Assert-SetupChildren $destination $expected
        return ,$published
    } catch {
        foreach ($item in $published) { $item.Dispose() }
        if ($retired) {
            if ([SetupFileSystem]::Exists($destination)) {
                $partial = [SetupFileSystem]::OpenMutableDirectory($destination)
                try { $partial.Rename($stage + '.partial') } finally { $partial.Dispose() }
            }
            $retired.Rename($destination)
        }
        throw
    }
}

function Remove-SetupLegacyLayout($legacy, $legacyClaim, $legacyRoot, $obsolete, $destination, $versions, $stage) {
    $legacy.Delete(); $legacyClaim.Delete()
    foreach ($folder in $obsolete) { if ($folder.FullName -ine $destination) { [IO.Directory]::Delete($folder.FullName,$true) } }
    $legacyRoot.Dispose()
    $oldStage = Join-Path $versions '.staging'
    if ([IO.Directory]::Exists($oldStage) -and -not @(Get-ChildItem -LiteralPath $oldStage -Force).Count) { [IO.Directory]::Delete($oldStage) }
    if (@(Get-ChildItem -LiteralPath $versions -Force).Count) {
        $leftovers = $stage + '.legacy'
        [IO.Directory]::Move($versions,$leftovers)
        Write-Warning ([Massdex.SyncShark.SetupMessages]::Text('preparation.retained',[object[]]@($leftovers)))
    } else { [IO.Directory]::Delete($versions) }
}

function Invoke-SetupInstall([string]$Archive, [string]$Root, [scriptblock]$Register, [scriptblock]$Stop, [scriptblock]$ValidatePackage) {
    $Root = [IO.Path]::GetFullPath($Root)
    $parents = Open-SetupDirectories $Root -Create
    $product = $parents[0]; $backup = $null
    $verified = $reservation = $package = $restart = $claim = $legacy = $legacyRoot = $legacyClaim = $stageHandle = $published = $retired = $null
    try {
        $claim = Open-SetupInstallClaim (Join-Path $Root $script:SetupLockFile)
        Clear-SetupPreparation $Root
        $parents.Insert(0,[SetupFileSystem]::OpenDirectory((Join-Path $Root '.staging')))
        $stage = Join-Path $Root ('.staging/' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $stage -ErrorAction Stop | Out-Null
        $stageHandle = [SetupFileSystem]::OpenDirectory($stage)
        Expand-Archive -LiteralPath $Archive -DestinationPath $stage
        $expected = Get-SetupTree $stage
        Assert-SetupPayload $expected $Archive
        $version = Get-SetupStageVersion $stage $expected
        $destination = Join-Path $Root 'app'
        $legacyPath = Join-Path $Root 'active'
        $versions = Join-Path $Root 'versions'
        $legacyTarget = $null
        $obsolete = @()
        if ([SetupFileSystem]::Exists($legacyPath)) {
            $legacyRoot = [SetupFileSystem]::OpenDirectory($versions)
            $legacyClaim = Open-SetupInstallClaim (Join-Path $versions $script:SetupLockFile)
            $legacy = [SetupFileSystem]::OpenJunction($legacyPath)
            $legacyTarget = $legacy.JunctionTarget()
            if ([IO.Path]::GetDirectoryName($legacyTarget) -ine $versions -or [IO.Path]::GetFileName($legacyTarget) -notmatch '^\d+\.\d+\.\d+$') { throw ([Massdex.SyncShark.SetupMessages]::Text('manifest.invalid',[object[]]@())) }
            $obsolete = @(Get-ChildItem -LiteralPath $versions -Force -Directory | Where-Object Name -match '^\d+\.\d+\.\d+$')
        }
        $fixed = [SetupFileSystem]::Exists($destination)
        if ($fixed) {
            $published = Open-SetupInstalledTree $destination $version $Archive
            if (-not $published) { $obsolete += Get-Item -LiteralPath $destination }
        }
        if (-not $published) { $verified = Open-SetupTree $stage $expected }
        if ($ValidatePackage) {
            $source = if ($published) { $destination } else { $stage }
            $package = & $ValidatePackage $source $version
        }
        if ($legacyTarget) { Assert-SetupUpgrade $version (Get-SetupLegacyVersion $legacyTarget) }
        $restart = Stop-SetupPredecessors $Root $stage $obsolete $Stop
        if ($Stop -and -not $published) {
            $reservation = Open-SetupHostReservation
            $backup = Backup-SetupDatabase $Root $version
        }
        if (-not $published) {
            if ($fixed) {
                $retired = [SetupFileSystem]::OpenMutableDirectory($destination)
                $retired.Rename($stage + '.retired')
            }
            $published = Publish-SetupTree $stage $destination $expected $retired
        }
        try {
            if ($Register) { & $Register $version $legacyTarget $package }
        } finally {
            foreach ($item in $verified) { $item.Dispose() }; $verified = $null
            $unused = $stageHandle.Path; $stageHandle.Dispose(); $stageHandle = $null; Remove-SetupPredecessor $unused $expected
            if ($retired) { $retired.Dispose(); Remove-SetupPredecessor $retired.Path }
        }
        if ($reservation) { $reservation.Dispose(); $reservation = $null }
        if ($restart) {
            & (Join-Path $destination $script:SetupCli) ($script:SetupHostStart.Split(' ')) | Out-Null
            if ($LASTEXITCODE -ne 0) { throw ([Massdex.SyncShark.SetupMessages]::Text('host.restart',[object[]]@($version,$LASTEXITCODE))) }
            $null = $restart.DeleteIfEmpty()
        }
        if ($legacy) {
            Remove-SetupLegacyLayout $legacy $legacyClaim $legacyRoot $obsolete $destination $versions $stage
        }
        if ($backup) { Remove-SetupOldBackups $product $backup }
        return $version
    } finally {
        foreach ($item in $verified) { $item.Dispose() }
        foreach ($item in $published) { $item.Dispose() }
        foreach ($item in @($reservation,$restart,$retired,$legacy,$legacyClaim,$legacyRoot,$stageHandle,$claim) + $parents.ToArray()) { if ($item) { $item.Dispose() } }
    }
}

if (-not $FunctionsOnly) {
    try {
        $root = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) '@PRODUCT@'
        $version = Invoke-SetupInstall $Payload $root {
            param($version,$previousTarget,$package)
            Import-Module (Join-Path (Join-Path $root 'app') '@REGISTRATION@') -Force
            Invoke-SyncSharkAppRegistration $version Register -PreviousTarget $previousTarget -HostExecutable $script:SetupHost -DesktopExecutable '@DESKTOP@' -ProductRoot $root -UninstallEntry '@UNINSTALL@' -Candidate $package
            Invoke-SyncSharkAppRegistration $version Verify -HostExecutable $script:SetupHost -DesktopExecutable '@DESKTOP@' -ProductRoot $root -UninstallEntry '@UNINSTALL@' -Candidate $package
        } {
            param($candidate,$obsolete)
            . (Join-Path $candidate '@UNINSTALL@')
            foreach ($folder in $obsolete) {
                $held = [SetupFileSystem]::OpenDirectory($folder.FullName)
                try {
                    $path = Join-Path $folder.FullName '@DESKTOP@'
                    if ([SetupFileSystem]::Exists($path)) {
                        $desktop = [SetupFileSystem]::OpenFile($path)
                        try { Stop-PackageDesktop $desktop } finally { $desktop.Dispose() }
                    }
                } finally { $held.Dispose() }
            }
            & $script:StopPackageHost (Join-Path $candidate $script:SetupCli)
        } -ValidatePackage {
            param($source,$version)
            Import-Module (Join-Path $source '@REGISTRATION@') -Force
            Read-SyncSharkSetupPackage $source $version
        }
        Write-Output ([Massdex.SyncShark.SetupMessages]::Text('install.success',[object[]]@($version)))
    }
    catch { [Console]::Error.WriteLine($_); exit 1 }
}
