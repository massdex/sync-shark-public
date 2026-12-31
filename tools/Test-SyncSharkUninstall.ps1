# Requires Windows PowerShell 5.1 or later and NTFS.
# Run against a disposable built and extracted house package, never an installed copy. The caller has loaded setup.ps1.
[CmdletBinding(DefaultParameterSetName='Archive')]
param([Parameter(Mandatory)][string]$Root,[Parameter(Mandatory,ParameterSetName='Archive')][string]$Archive,
    [scriptblock]$Stop,[Parameter(Mandatory,ParameterSetName='Cases')][switch]$Cases)
$ErrorActionPreference='Stop'
$rootPath=[IO.Path]::GetFullPath($Root)
function Assert-Disposable([string]$Path) {
    Write-Host "Fixture root: $Path"
    $real = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Massdex') + '\'
    $prefix = $Path.TrimEnd('\') + '\'
    if (!$prefix.StartsWith([IO.Path]::GetTempPath(),[StringComparison]::OrdinalIgnoreCase) -or
        $prefix.StartsWith($real,[StringComparison]::OrdinalIgnoreCase) -or $real.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe fixture' }
    $chain = [SetupFileSystem]::OpenAncestry($Path,$false)
    try {
        if ($chain[-1].GetFinalPath() -match '(?i)\\Massdex(\\|$)') { throw 'Unexpected product location' }
    } finally { foreach ($item in $chain) { $item.Dispose() } }
}
Assert-Disposable $rootPath
if ($Cases) {
    if ([IO.Directory]::GetFileSystemEntries($rootPath).Length) { throw 'Expected a fresh test folder' }
    $source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'SyncShark.Uninstall.ps1'))
    $fake = @'
$global:LASTEXITCODE = 0
$verb = $args[0] + ' ' + $args[1]
$calls.Add($verb)
if ($verb -eq 'settings save') {
    $scriptPath.Value = $args[3]
    if (![IO.Path]::GetFullPath($args[3]).StartsWith($rootPath+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Outside fixture' }
    [IO.File]::WriteAllText($args[3],$snapshot)
}
if ($verb -eq $fault) {
    $global:LASTEXITCODE = $code
    return 'private failure'
}
switch ($verb) {
    'settings save' { return $args[3] }
    'accounts list' { return '[{"id":"one"},{"id":"two","verified":false}]' }
    'drives list' { return '[{"account":"one","preference":{}},{"account":"two","preference":null}]' }
    'drives disable' { if (($args -join ' ') -eq 'drives disable --account one --confirm') { return } }
    'pairs remove' { if (($args -join ' ') -eq "pairs remove --pair $pairId --choice now") { return } }
    'bin empty' { if (($args -join ' ') -eq 'bin empty --confirm') { return } }
    'accounts disconnect' {
        $disconnected.Add($args[3])
        if ($args[2] -eq '--account' -and $args[3] -in 'one','two') { return }
    }
    'host stop' { return }
}
$global:LASTEXITCODE = 2
'@
    $sequence = 'settings save','accounts list','drives list','drives disable','pairs remove','bin empty','accounts disconnect','accounts disconnect','host stop','unregister'
    $folders = 'engine','state','logs','backups','updates'
    $pairId = [guid]::NewGuid().ToString('N')
    function Test-Choice([string]$Case,[string]$fault='', [int]$code=0) {
        $label = $Case
        $base = Join-Path $rootPath ([guid]::NewGuid().ToString('N'))
        $fixture = Join-Path $base 'package'
        $app = Join-Path $fixture 'app'
        [void][IO.Directory]::CreateDirectory((Join-Path $app 'tools'))
        Assert-Disposable $fixture
        $outside = [IO.Directory]::CreateDirectory((Join-Path $base 'outside')).FullName
        [IO.File]::WriteAllText((Join-Path $outside 'keep'),'safe')
        foreach ($folder in $folders + @('Recovery','.staging','other','app')) {
            $dir = [IO.Directory]::CreateDirectory((Join-Path $fixture $folder)).FullName
            [IO.File]::WriteAllText((Join-Path $dir 'keep'),'sentinel')
        }
        $members = foreach ($name in 'fake.ps1','host.txt') {
            $path = Join-Path $app $name
            [IO.File]::WriteAllText($path,$fake)
            @{Path=$name;Hash=(Get-FileHash -LiteralPath $path).Hash}
        }
        $record = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $members -Compress)))
        $entry = Join-Path $app 'tools/SyncShark.Uninstall.ps1'
        $built = $source.Replace('@PUBLISHED_MEMBERS@',$record).Replace('@PUBLISHED_VERSION@','1.2.3').Replace('@HOST@','host.txt').Replace('@CLI@','fake.ps1').Replace('@UNINSTALL@','tools/SyncShark.Uninstall.ps1').Replace('@PROGRAM@','app').Replace('@SETUPLOCK@','setup.lock').Replace('@ENGINE@','engine').Replace('@HOSTSTOP@','host stop')
        [IO.File]::WriteAllText($entry,$built)
        $calls = [Collections.Generic.List[string]]::new()
        $disconnected = [Collections.Generic.List[string]]::new()
        $scriptPath = [ref]([string]'')
        . $entry
        if ($calls.Count -or !(Test-Path -LiteralPath $entry)) { throw 'Update changed the package' }
        $local = switch ($Case) {
            'gone' { Join-Path $base 'gone' }
            'disconnected' {
                $letter = ([int][char]'Z'..[int][char]'A') | ForEach-Object { [char]$_ } | Where-Object { "${_}:\" -notin [Environment]::GetLogicalDrives() } | Select-Object -First 1
                if (!$letter) { throw 'No unused drive letter' }
                "${letter}:\absent"
            }
            'outside-link' { (New-Item -ItemType Junction -Path (Join-Path $base 'alias') -Target $outside).FullName }
            'empty-run' {
                [void][IO.Directory]::CreateDirectory((Join-Path $fixture 'Drive images/run'))
                $outside
            }
            'inside' { Join-Path $fixture 'logs' }
            'equal' { $fixture }
            'around' { $base }
            'case' { $fixture.ToUpperInvariant() }
            'link' { (New-Item -ItemType Junction -Path (Join-Path $base 'alias') -Target $fixture).FullName }
            default { $outside }
        }
        $version = if ($Case -eq 'next-version') { 3 } else { 2 }
        $snapshot = @{version=$version;pairs=@{$pairId=@{localRoot=$local}}} | ConvertTo-Json -Depth 4
        if ($Case -eq 'invalid') { $snapshot = '{"version":2,"pairs":[]}' }
        if ($Case -eq 'missing') { $snapshot = '{"version":2,"pairs":{"a":{}}}' }
        if ($Case -eq 'linked-child') { $null = New-Item -ItemType Junction -Path (Join-Path $fixture 'logs/link') -Target $outside }
        if ($Case -in 'labelled','unlabelled') {
            $images = [IO.Directory]::CreateDirectory((Join-Path $fixture 'Drive images/run')).FullName
            [IO.File]::WriteAllText((Join-Path $images 'body'),'edit')
            if ($Case -eq 'labelled') { [IO.File]::WriteAllText((Join-Path $images 'failed.json'),'{}') }
        }
        $success = 'success','next-version','linked-child','gone','disconnected','empty-run','cloud'
        $expected = switch ($Case) {
            'unchecked' { 'host stop','unregister' }
            'failure' { $sequence[0..([array]::IndexOf($sequence,$fault))] }
            { $_ -in 'labelled','unlabelled' } { $sequence[0..3] }
            { $_ -in $success -or $_ -eq 'interrupt' } { $sequence }
            default { 'settings save' }
        }
        $failed = $false
        $unregister = {
            $calls.Add('unregister')
            if ($Case -eq 'interrupt') { throw 'cut off' }
        }
        if ($Case -eq 'cloud') {
            Assert-Disposable $outside
            [FixtureCloud]::Register($outside)
        }
        try {
            if ($Case -eq 'cloud' -and !([IO.File]::GetAttributes($outside) -band [IO.FileAttributes]::ReparsePoint)) { throw 'Expected cloud mark' }
            Remove-SyncSharkPackage $fixture $unregister $script:StopPackageHost -RemoveData:($Case -ne 'unchecked')
        }
        catch {
            $failed = $true
            if ($Case -eq 'success') { throw }
            if ($_.Exception.Message -match 'private failure|outside|fixture-one') { throw 'Private details escaped' }
        }
        finally { if ($Case -eq 'cloud') { [FixtureCloud]::Unregister($outside) } }
        if (($calls -join '|') -cne ($expected -join '|')) { throw "Wrong sequence for $Case $fault $code : $calls" }
        if ($scriptPath.Value -and [IO.Directory]::Exists([IO.Path]::GetDirectoryName($scriptPath.Value))) { throw 'Settings copy remained' }
        if ($Case -eq 'interrupt') {
            if (!$failed -or ![IO.File]::Exists($entry)) { throw 'Retry entry lost' }
            $Case = 'success'
            Assert-Disposable $fixture
            Remove-SyncSharkPackage $fixture $unregister $script:StopPackageHost
            $failed = $false
        }
        $done = $Case -eq 'unchecked' -or $Case -in $success
        if ($failed -eq $done -or [IO.File]::Exists($entry) -eq $done) { throw "Wrong outcome: $Case" }
        foreach ($folder in $folders) {
            $keep = !$done -or $Case -eq 'unchecked' -or ($Case -eq 'linked-child' -and $folder -eq 'logs')
            if ([IO.File]::Exists((Join-Path $fixture "$folder/keep")) -ne $keep) { throw "Wrong data disposition: $Case $folder" }
        }
        foreach ($name in 'Recovery','.staging','other','app') {
            if (![IO.File]::Exists((Join-Path $fixture "$name/keep"))) { throw 'Foreign data lost' }
        }
        if ([IO.File]::ReadAllText((Join-Path $outside 'keep')) -ne 'safe') { throw 'Target changed' }
        if ($Case -in 'labelled','unlabelled' -and [IO.File]::ReadAllText((Join-Path $images 'body')) -ne 'edit') { throw 'Unsent edit lost' }
        if ($done -and $Case -ne 'unchecked' -and ($disconnected -join ',') -ne 'one,two') { throw 'Missing account' }
        Write-Host "PASS $label $fault $code"
    }
    foreach ($caseName in 'success','unchecked','inside','equal','around','case','link','invalid','missing','labelled','unlabelled','linked-child','interrupt') { Test-Choice $caseName }
    foreach ($verb in ($sequence | Where-Object { $_ -ne 'unregister' } | Select-Object -Unique)) {
        foreach ($status in 1,2,3) { Test-Choice failure $verb $status }
    }
    # cfapi.h: one disposable Cloud Files root, without a shell entry or a running provider.
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class FixtureCloud {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Registration {
        public int Size;
        public string Name, Version;
        public IntPtr Root;
        public int RootLength;
        public IntPtr File;
        public int FileLength;
        public Guid Provider;
    }
    [DllImport("cldapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int CfRegisterSyncRoot(string path, ref Registration registration, int[] policies, int flags);
    [DllImport("cldapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int CfUnregisterSyncRoot(string path);
    public static void Register(string path) {
        var provider = new Registration { Size = Marshal.SizeOf(typeof(Registration)), Name = "Fixture", Version = "1", Provider = Guid.NewGuid() };
        // CF_SYNC_POLICIES: full hydration, always full population, default remaining policies.
        int[] policies = { 0, 2, 3, 0, 0, 0 };
        policies[0] = Buffer.ByteLength(policies);
        Marshal.ThrowExceptionForHR(CfRegisterSyncRoot(path, ref provider, policies, 0));
    }
    public static void Unregister(string path) { Marshal.ThrowExceptionForHR(CfUnregisterSyncRoot(path)); }
}
'@
    $failures = foreach ($caseName in 'next-version','outside-link','gone','disconnected','empty-run','cloud') {
        try { Test-Choice $caseName | Out-Host }
        catch { "${caseName}: $_" }
    }
    if ($failures) { throw ($failures -join "`n") }
    return
}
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
