# Requires Windows PowerShell 5.1 or later and NTFS.
# Run against a disposable built and extracted house package, never an installed copy. The caller has loaded setup.ps1.
param([Parameter(Mandatory)][string]$Root,[Parameter(Mandatory)][string]$Archive,[scriptblock]$Stop)
$ErrorActionPreference='Stop'
$rootPath=[IO.Path]::GetFullPath($Root)
if (-not $rootPath.StartsWith([IO.Path]::GetTempPath(),[StringComparison]::OrdinalIgnoreCase)) { throw 'Expected a disposable fixture directory.' }
$target=Join-Path $rootPath 'app'
$drop=Join-Path $target 'tools/SyncShark.Uninstall.ps1'
. $drop
# Create-new: the sentinels never overwrite a file already in the caller's fixture tree.
function New-Sentinel([string]$Path,[string]$Text) { $s=[IO.File]::Open($Path,[IO.FileMode]::CreateNew); try { $b=[Text.Encoding]::UTF8.GetBytes($Text); $s.Write($b,0,$b.Length) } finally { $s.Dispose() } }
$state=Join-Path $rootPath 'state'; [void][IO.Directory]::CreateDirectory($state)
New-Sentinel (Join-Path $state 'keep.txt') 'user state'
New-Sentinel (Join-Path $target 'foreign.txt') 'not a package member'
$restart = Join-Path $rootPath 'setup.restart'
New-Sentinel $restart ''
Set-Content -LiteralPath $restart -Stream 'fixture' -Value 'foreign' -NoNewline
$unregistered=[Collections.Generic.List[string]]::new()
Remove-SyncSharkPackage $rootPath {
    param($version)
    if ($version -ne $script:PackageVersion) { throw 'Wrong registered version.' }
    $unregistered.Add([string]$version)
} $Stop
if ($unregistered.Count -ne 1) { throw 'Expected exactly one unregister after successful removal.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=[IO.Compression.ZipFile]::OpenRead($Archive)
try {
    $entries=@($zip.Entries | Where-Object Name)
    if (-not $entries.Count) { throw 'Empty package oracle.' }
    foreach ($entry in $entries) {
        if ([SetupFileSystem]::Exists((Join-Path $target $entry.FullName))) { throw "Uninstall left archive member: $($entry.FullName)" }
    }
} finally { $zip.Dispose() }
if ([IO.File]::ReadAllText((Join-Path $state 'keep.txt')) -cne 'user state' -or [IO.File]::ReadAllText((Join-Path $target 'foreign.txt')) -cne 'not a package member' -or
    (Get-Content -LiteralPath $restart -Stream 'fixture' -Raw) -cne 'foreign') { throw 'Uninstall damaged unowned files.' }
