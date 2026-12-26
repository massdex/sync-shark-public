# Requires Windows PowerShell 5.1. setup.ps1 loads it after SetupFileSystem and SetupMessages.
# Copies the store before an update and keeps only the newest copy (one fixed backup).
$script:SetupDatabaseName = 'core-v[0-9]+\.db'
$script:SetupDatabaseSuffixes = '-wal','-shm','-journal', ''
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
                        # What is read last stays in memory: the copy first, then the database that the first start needs.
                        try { if ($copy.Hash() -cne $source.Hash()) { throw ([Massdex.SyncShark.SetupMessages]::Text('recovery.changed',[object[]]@($target))) } } finally { $copy.Dispose() }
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
                foreach ($entry in [IO.Directory]::GetFileSystemEntries($folder)) {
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
