# Requires Windows PowerShell 5.1 or later, CIM, NTFS and the .NET Framework 4.x C# compiler.
# Runs the real setup executable around a harmless embedded script: what it extracts, how it starts it, what it leaves.
$ErrorActionPreference = 'Stop'
$installer = Join-Path (Split-Path $PSScriptRoot) 'Installer'
# Run the real shell with a harmless embedded setup script. Its marker is not owned by the shell.
$case = Join-Path ([IO.Path]::GetTempPath()) ('setup-shell-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($case)
$probe = Join-Path $case 'setup.ps1'; $record = Join-Path $case 'extracted.txt'
[IO.File]::WriteAllText($probe, @'
param($Payload)
$ErrorActionPreference = 'Stop'
if ([IO.File]::ReadAllText($Payload) -cne 'fixture') { exit 3 }
foreach ($name in 'payload.zip','setup.ps1','SetupBackup.ps1','SetupApproval.ps1','SyncShark.Registration.psm1','HostPipeAdmission.cs','SetupFileSystem.cs','SetupMessages.cs','setup-strings.xml') {
    try { $file = [IO.File]::OpenWrite((Join-Path $PSScriptRoot $name)); $file.Dispose(); exit 4 } catch [IO.IOException] {}
}
try { [IO.File]::Move($Payload,$Payload+'-moved'); exit 7 } catch [IO.IOException] {}
try { [IO.Directory]::Move($PSScriptRoot,$PSScriptRoot+'-moved'); exit 5 } catch [IO.IOException] {}
[IO.File]::WriteAllText($env:SETUP_FIXTURE_RECORD,$PSScriptRoot)
[IO.File]::WriteAllText($env:SETUP_FIXTURE_RECORD + '.command',[Environment]::CommandLine)
if ($env:SETUP_FIXTURE_FOREIGN) { [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'foreign.txt'),'preserved'); exit 23 }
exit 0
'@)
$archive = Join-Path $case 'payload.zip'; [IO.File]::WriteAllText($archive,'fixture')
$exe = Join-Path $case 'setup.exe'; $compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$native = switch ((Get-CimInstance Win32_Processor | Select-Object -First 1).Architecture) { 9 { 'x64' }; 12 { 'arm64' }; default { throw 'Unsupported fixture processor.' } }
$resources = @("/resource:$archive,payload-$native.zip", "/resource:$probe,setup.ps1", "/resource:$(Join-Path $installer '../core/SyncShark.Host/HostPipeAdmission.cs'),HostPipeAdmission.cs")
foreach ($name in 'SetupBackup.ps1','SetupApproval.ps1','SyncShark.Registration.psm1','SetupFileSystem.cs','SetupMessages.cs','setup-strings.xml') { $resources += ("/resource:" + (Join-Path $installer $name) + ',' + $name) }
function Build-FixtureShell($source, $resources) {
    & $compiler /nologo /target:exe /reference:System.Xml.dll /reference:System.Windows.Forms.dll ("/out:" + $exe) @resources $source (Join-Path $installer 'SetupMessages.cs') (Join-Path $installer 'SetupFileSystem.cs')
    if ($LASTEXITCODE) { throw 'Fixture shell compilation failed.' }
}
$source = Join-Path $installer 'SyncSharkSetup.cs'
Build-FixtureShell $source $resources
$saved = $env:SETUP_FIXTURE_RECORD
try {
    $env:SETUP_FIXTURE_RECORD = $record
    foreach ($expectedExit in 0,23) {
        $env:SETUP_FIXTURE_FOREIGN = if ($expectedExit) { 'yes' }
        $stderr = Join-Path $case "exit-$expectedExit.stderr"
        $child = Start-Process $exe -PassThru -Wait -RedirectStandardError $stderr
        try { if ($child.ExitCode -ne $expectedExit) { throw "Expected child exit $expectedExit, got $($child.ExitCode)." } } finally { $child.Dispose() }
        if ([IO.File]::ReadAllText($record + '.command') -notmatch '-NonInteractive -NoProfile -ExecutionPolicy Bypass -File ') { throw 'Setup lost its process-scoped start policy.' }
        $root = [IO.File]::ReadAllText($record)
        $said = [IO.File]::ReadAllText($stderr).Trim()
        if (-not $expectedExit) {
            if ([IO.Directory]::Exists($root) -or $said) { throw "A good run left its temporary folder or a message: $said" }
            continue
        }
        # Only what somebody else put there stays, and setup names the folder.
        $left = @(Get-ChildItem -LiteralPath $root -Force)
        if ($left.Count -ne 1 -or [IO.File]::ReadAllText((Join-Path $root 'foreign.txt')) -cne 'preserved') { throw 'Cleanup kept its own files or changed a foreign one.' }
        if (-not $said.Contains($root)) { throw 'Setup did not name the folder it kept.' }
    }
} finally { $env:SETUP_FIXTURE_RECORD = $saved; $env:SETUP_FIXTURE_FOREIGN = $null }
$shell = [IO.File]::ReadAllText($source)
# An interactive user sees the folder that stays in a dialog, and none after a clean run. The variant records its dialogs.
$dialogs = Join-Path $case 'dialogs.cs'; $shown = $record + '.shown'
$variant = [regex]::Replace($shell, 'bool interactive = [^;]+;', 'bool interactive = true;')
if ($variant -ceq $shell -or -not $variant.Contains('MessageBox.Show(')) { throw 'Setup dialog fixture did not bind.' }
[IO.File]::WriteAllText($dialogs, $variant.Replace('MessageBox.Show(', 'Shown.Show(') + @'

internal static class Shown
{
    public static void Show(string text, string title, MessageBoxButtons buttons, MessageBoxIcon icon)
    {
        File.AppendAllText(Environment.GetEnvironmentVariable("SETUP_FIXTURE_RECORD") + ".shown", icon + ": " + text);
    }
}
'@)
Build-FixtureShell $dialogs $resources
try {
    $env:SETUP_FIXTURE_RECORD = $record
    foreach ($foreign in $null,'yes') {
        $env:SETUP_FIXTURE_FOREIGN = $foreign
        $child = Start-Process $exe -PassThru -Wait -RedirectStandardError (Join-Path $case 'dialogs.stderr')
        $child.Dispose()
        $said = if ([IO.File]::Exists($shown)) { [IO.File]::ReadAllText($shown) } else { '' }
        $root = [IO.File]::ReadAllText($record)
        if (-not $foreign -and $said) { throw "A clean run showed a dialog: $said" }
        if ($foreign -and -not ($said.StartsWith('Warning: ') -and $said.Contains($root))) { throw "The folder setup kept was not shown: $said" }
    }
} finally { $env:SETUP_FIXTURE_RECORD = $saved; $env:SETUP_FIXTURE_FOREIGN = $null }
# Fail after extraction but before PowerShell starts.
$unlaunchable = Join-Path $case 'unlaunchable.cs'
$variant = $shell.Replace('"powershell.exe"', '"missing-setup-" + Guid.NewGuid().ToString("N") + ".exe"')
if ($variant -ceq $shell) { throw 'Setup launch fixture did not bind.' }
[IO.File]::WriteAllText($unlaunchable,$variant)
$scratch = [IO.Directory]::CreateDirectory((Join-Path $case 'launch')).FullName
Build-FixtureShell $unlaunchable $resources
$savedTmp = $env:TMP
try {
    $env:TMP = $scratch
    $child = Start-Process $exe -PassThru -Wait -RedirectStandardError (Join-Path $case 'launch.stderr')
    try { if ($child.ExitCode -ne 1) { throw 'Expected a failed launch.' } } finally { $child.Dispose() }
} finally { $env:TMP = $savedTmp }
if (@([IO.Directory]::GetDirectories($scratch,'SyncShark-Setup-*')).Count) { throw 'Setup left its temporary folder after a failed launch.' }
$wrong = if ($native -eq 'arm64') { 'x64' } else { 'arm64' }
$resources[0] = "/resource:$archive,payload-$wrong.zip"
Build-FixtureShell $source $resources
$stderr = Join-Path $case 'wrong-arch.stderr'
$child = Start-Process $exe -PassThru -Wait -RedirectStandardError $stderr
try {
    $text = ([xml][IO.File]::ReadAllText((Join-Path $installer 'setup-strings.xml'))).SelectSingleNode("/messages/message[@key='shell.architecture']").InnerText -f $wrong,$native
    if ($child.ExitCode -ne 1 -or [IO.File]::ReadAllText($stderr).Trim() -cne $text) { throw 'Wrong-architecture setup was not refused before extraction.' }
} finally { $child.Dispose() }
