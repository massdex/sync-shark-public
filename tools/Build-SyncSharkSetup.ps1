# Requires Windows, PowerShell 7.6+ (.NET 10+), and the .NET Framework C# compiler.
#Requires -Version 7.6
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishedApp,
    [Parameter(Mandatory)][string]$BuildRoot,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateSet('x64','arm64')][string]$Architecture='x64',
    [switch]$StageOnly
)
$ErrorActionPreference = 'Stop'
$repository = Split-Path $PSScriptRoot
$PublishedApp = [IO.Path]::GetFullPath($PublishedApp).TrimEnd('\','/')
Import-Module (Join-Path $PSScriptRoot 'SyncShark.Release.psm1')
$names = Get-SyncSharkInstallerNames $BuildRoot
$files = [string[]]$names.InstalledFiles
if(![IO.File]::Exists((Join-Path $PublishedApp (Join-Path $names.DriveFolder $names.DriveSource)))) { throw 'The corresponding drive mount source is missing.' }
$uninstallPath = @($files | Where-Object { $_.EndsWith('.ps1',[StringComparison]::Ordinal) })
$registration = @($files | Where-Object { $_.EndsWith('.psm1',[StringComparison]::Ordinal) })
if ($uninstallPath.Count -ne 1 -or $registration.Count -ne 1) { throw 'Expected one uninstall entry and one registration module.' }
# Command words come from the CLI catalog that owns them.
$commands = (Get-Content -Raw -LiteralPath (Join-Path $repository 'core/SyncShark.Core/engine-cli.json') | ConvertFrom-Json).commands
$command = @{}; foreach ($key in 'Status','HostStart','HostStop') { $text = @($commands | Where-Object key -ceq $key); if ($text.Count -ne 1) { throw "Missing CLI command: $key" }; $command[$key] = $text[0].command }
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $PublishedApp $names.HostExecutable)).ProductVersion.Split('+')[0]
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'The published application has no stable version.' }
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$work = if ($StageOnly) { $OutputDirectory } else { Join-Path $OutputDirectory ('setup-build-' + [guid]::NewGuid().ToString('N')) }
$payload = Join-Path $work $names.ProgramFolder; [void](New-Item -ItemType Directory -Path $payload -ErrorAction Stop)
$tokens = @{
    '@UNINSTALL@'=$uninstallPath[0]; '@REGISTRATION@'=$registration[0]; '@CLI@'=$names.CliExecutable; '@HOST@'=$names.HostExecutable
    '@DESKTOP@'=$names.DesktopExecutable; '@PRODUCT@'=$names.ProductFolder; '@SETUPLOCK@'=$names.SetupLockFile; '@ENGINE@'=$names.EngineFolder
    '@PROGRAM@'=$names.ProgramFolder; '@STAGING@'=$names.StagingFolder; '@RESTART@'=$names.RestartFile
    '@STATUS@'=$command.Status; '@HOSTSTART@'=$command.HostStart; '@HOSTSTOP@'=$command.HostStop; '@HOSTABSENT@'=[string]$names.HostAbsentExitCode
    '@TITLE@'=(Get-Content -Raw -LiteralPath (Join-Path $repository 'core/SyncShark.Host/Presentation/client-strings.json') | ConvertFrom-Json).AppName
    '@PUBLISHED_VERSION@'=$version
}
# Every token stands inside a single-quoted PowerShell string.
function Expand-Script([string[]]$Paths) {
    $text = @(foreach ($path in $Paths) { [IO.File]::ReadAllText((Join-Path $repository $path)) }) -join "`r`n"
    foreach ($token in $tokens.Keys) { $text = $text.Replace($token, $tokens[$token].Replace("'", "''")) }
    $text
}
Add-Type -Path (Join-Path $repository 'ExplorerMenu/SyncShark.IdentityPackage.cs')
$roles = (Get-SyncSharkSignerIdentity).roles
$tokens['@REGISTRATION_FACTS@'] = [ordered]@{
    contract = Get-Content -Raw -LiteralPath (Join-Path $repository 'ExplorerMenu/contract.json') | ConvertFrom-Json
    appName = $tokens['@TITLE@']; vendor = [IO.Path]::GetDirectoryName($names.ProductFolder); programFolder = $names.ProgramFolder; launcher = [SyncSharkIdentityPackage]::LauncherName
    packageFile = @($files | Where-Object { $_.EndsWith('.msix', [StringComparison]::Ordinal) })[0]
    package = @{ subject = $roles.package.subject; thumbprint = $roles.package.thumbprints[-1] }
    publisher = @{ subject = $roles.publisher.subject; thumbprint = $roles.publisher.thumbprints[-1] }
} | ConvertTo-Json -Compress
$members = @(foreach ($name in $files) {
    $target = Join-Path $payload $name
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
    if ($name -ceq $uninstallPath[0]) { continue }
    if ($name -ceq $registration[0]) {
        [IO.File]::WriteAllText($target, (Expand-Script 'ExplorerMenu/Registration.ps1', 'Installer/SetupApproval.ps1', 'Installer/SyncShark.Registration.psm1'))
    } else {
        $source = if ($name.StartsWith('tools/', [StringComparison]::Ordinal)) { Join-Path $repository 'Installer' ([IO.Path]::GetFileName($name)) } else { Join-Path $PublishedApp $name }
        [IO.File]::Copy($source, $target)
    }
    [ordered]@{ Path = $name; Hash = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash }
})
$tokens['@PUBLISHED_MEMBERS@'] = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $members -Compress)))
[IO.File]::WriteAllText((Join-Path $payload $uninstallPath[0]), (Expand-Script $uninstallPath[0]), [Text.UTF8Encoding]::new($false))
$paths = [Collections.Generic.HashSet[string]]::new($files,[StringComparer]::Ordinal)
foreach ($name in $files) {
    for ($parent=[IO.Path]::GetDirectoryName($name); $parent; $parent=[IO.Path]::GetDirectoryName($parent)) { [void]$paths.Add($parent.Replace('\','/') + '/') }
}
foreach ($item in Get-ChildItem -LiteralPath $payload -Force -Recurse) {
    $path = [IO.Path]::GetRelativePath($payload,$item.FullName).Replace('\','/')
    if ($item.PSIsContainer) { $path += '/' }
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or -not $paths.Remove($path)) { throw "Unexpected staged member: $path" }
}
if ($paths.Count) { throw "Missing staged members: $($paths -join ', ')" }
if ($StageOnly) { return }
foreach ($name in 'setup.ps1', 'SetupBackup.ps1', 'SetupApproval.ps1') {
    $script = (Expand-Script "Installer/$name").Replace('../core/SyncShark.Host/HostPipeAdmission.cs', 'HostPipeAdmission.cs')
    if ($script.Contains('../')) { throw "$name still references a repository path after the build rewrite." }
    [IO.File]::WriteAllText((Join-Path $work $name), $script, [Text.UTF8Encoding]::new($false))
}
$payloadName = "payload-$Architecture.zip"
$archive = Join-Path $work $payloadName
$zip = [IO.Compression.ZipFile]::Open($archive,[IO.Compression.ZipArchiveMode]::Create)
try { foreach ($name in $files) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $payload $name),$name) } }
finally { $zip.Dispose() }
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$setup = Join-Path $OutputDirectory (Get-SyncSharkSetupName $version $Architecture)
if (Test-Path -LiteralPath $setup) { throw 'Setup output already exists; use a new output directory.' }
$installer = Join-Path $repository 'Installer'
$resources = @("/resource:$archive,$payloadName", "/resource:$(Join-Path $repository 'core/SyncShark.Host/HostPipeAdmission.cs'),HostPipeAdmission.cs",
    "/resource:$(Join-Path $payload $registration[0]),$([IO.Path]::GetFileName($registration[0]))") +
    @('setup.ps1', 'SetupBackup.ps1', 'SetupApproval.ps1' | ForEach-Object { "/resource:$(Join-Path $work $_),$_" }) +
    @('SetupFileSystem.cs', 'SetupMessages.cs', 'setup-strings.xml' | ForEach-Object { "/resource:$(Join-Path $installer $_),$_" })
$sources = 'SyncSharkSetup.cs', 'SetupMessages.cs', 'SetupFileSystem.cs' | ForEach-Object { Join-Path $installer $_ }
& $compiler /nologo /target:exe /optimize+ /reference:System.Xml.dll /reference:System.Windows.Forms.dll "/out:$setup" @resources "/win32manifest:$(Join-Path $installer 'setup.manifest')" @sources
if ($LASTEXITCODE -ne 0) { throw "Setup compilation failed: $LASTEXITCODE" }
Write-Host "Unsigned setup: $setup. Owner signs this final executable separately. Retained build inputs: $work"
