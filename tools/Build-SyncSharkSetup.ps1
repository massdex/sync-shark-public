# Requires Windows, PowerShell 7.6+ (.NET 10+), and the .NET Framework C# compiler.
#Requires -Version 7.6
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishedApp,
    [Parameter(Mandatory)][string]$BuildRoot,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateSet('x64','arm64')][string]$Architecture='x64',
    [string]$OtherPublishedApp,
    [switch]$StageOnly
)
$ErrorActionPreference = 'Stop'
$repository = Split-Path $PSScriptRoot
$PublishedApp = [IO.Path]::GetFullPath($PublishedApp).TrimEnd('\','/')
Import-Module (Join-Path $PSScriptRoot 'SyncShark.Release.psm1')
$names = Get-SyncSharkInstallerNames $BuildRoot
$files = [string[]]$names.InstalledFiles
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
$payload = Join-Path $work 'app'; [void](New-Item -ItemType Directory -Path $payload -ErrorAction Stop)
$members = @(foreach ($name in $files) {
    $target = Join-Path $payload $name
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
    if ($name -ceq $uninstallPath[0]) { continue }
    $source = if ($name -ceq $registration[0]) { Join-Path $repository $name }
        elseif ($name.StartsWith('tools/',[StringComparison]::Ordinal)) { Join-Path (Join-Path $repository 'Installer') ([IO.Path]::GetFileName($name)) }
        else { Join-Path $PublishedApp $name }
    if ($name -ceq $registration[0]) {
        $include = ". (Join-Path `$PSScriptRoot '../ExplorerMenu/Registration.ps1')"
        $module = [IO.File]::ReadAllText($source)
        $lookup = "(Get-Content -Raw -LiteralPath (Join-Path `$PSScriptRoot 'SyncShark.SignerIdentity.json') | ConvertFrom-Json).roles"
        $roles = (Get-SyncSharkSignerIdentity).roles
        $subjects = [ordered]@{package=@{subject=$roles.package.subject};publisher=@{subject=$roles.publisher.subject}} | ConvertTo-Json -Compress
        # The installed module has no ExplorerMenu folder, so its one contract lookup is replaced by the contract itself.
        $contractLookup = "(Get-Content -Raw -LiteralPath (Join-Path `$PSScriptRoot '../ExplorerMenu/contract.json') | ConvertFrom-Json)"
        $contract = Get-Content -Raw -LiteralPath (Join-Path $repository 'ExplorerMenu/contract.json') | ConvertFrom-Json | ConvertTo-Json -Compress
        if (!$module.Contains($include) -or !$module.Contains($lookup) -or !$module.Contains($contractLookup)) { throw 'Missing Explorer registration source or signer lookup.' }
        $builder = "Add-Type -Path (Join-Path `$PSScriptRoot '../ExplorerMenu/SyncShark.IdentityPackage.cs')"
        $launcherLookup = '([SyncSharkIdentityPackage]::LauncherName)'
        if (!$module.Contains($builder) -or !$module.Contains($launcherLookup)) { throw 'Missing Explorer launcher lookup.' }
        Add-Type -Path (Join-Path $repository 'ExplorerMenu/SyncShark.IdentityPackage.cs')
        $module = $module.Replace($builder,'').Replace($launcherLookup,"'$([SyncSharkIdentityPackage]::LauncherName)'")
        # The signed standalone module also reports tree errors before the setup shell loads.
        $catalogLookup = "(Get-Content -Raw -LiteralPath (Join-Path `$PSScriptRoot '../Installer/setup-strings.xml'))"
        if (!$module.Contains($catalogLookup)) { throw 'Missing setup catalog lookup.' }
        $catalog = Get-Content -Raw -LiteralPath (Join-Path $repository 'Installer/setup-strings.xml')
        $module = $module.Replace($catalogLookup, "'$($catalog.Replace("'", "''"))'")
        $module = $module.Replace($contractLookup, "(ConvertFrom-Json '$($contract.Replace("'", "''"))')")
        $module = $module.Replace($lookup, "(ConvertFrom-Json '$($subjects.Replace("'", "''"))')")
        [IO.File]::WriteAllText($target,$module.Replace($include,[IO.File]::ReadAllText((Join-Path $repository 'ExplorerMenu/Registration.ps1'))))
    } else { [IO.File]::Copy($source,$target) }
    [ordered]@{Path=$name;Hash=(Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash}
})
$encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $members -Compress)))
$uninstall = [IO.File]::ReadAllText((Join-Path $repository $uninstallPath[0])).Replace('@PUBLISHED_MEMBERS@',$encoded).Replace('@PUBLISHED_VERSION@',$version).Replace('@UNINSTALL@',$uninstallPath[0]).Replace('@CLI@',$names.CliExecutable).Replace('@HOST@',$names.HostExecutable).Replace('@DESKTOP@',$names.DesktopExecutable).Replace('@PRODUCT@',$names.ProductFolder).Replace('@SETUPLOCK@',$names.SetupLockFile).Replace('@REGISTRATION@',$registration[0]).Replace('@HOSTSTOP@',$command.HostStop)
[IO.File]::WriteAllText((Join-Path $payload $uninstallPath[0]),$uninstall,[Text.UTF8Encoding]::new($false))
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
$layout = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $files -Compress)))
$install = [IO.File]::ReadAllText((Join-Path $repository 'Installer/setup.ps1')).Replace('@UNINSTALL@',$uninstallPath[0]).Replace('@LAYOUT@',$layout).Replace('@CLI@',$names.CliExecutable).Replace('@HOST@',$names.HostExecutable).Replace('@DESKTOP@',$names.DesktopExecutable).Replace('@PRODUCT@',$names.ProductFolder).Replace('@SETUPLOCK@',$names.SetupLockFile).Replace('@REGISTRATION@',$registration[0]).Replace('@STATUS@',$command.Status).Replace('@HOSTSTART@',$command.HostStart).Replace('@HOSTABSENT@',[string]$names.HostAbsentExitCode)
[IO.File]::WriteAllText((Join-Path $work 'setup.ps1'),$install,[Text.UTF8Encoding]::new($false))
$payloads = [ordered]@{ $Architecture = $payload }
if ($OtherPublishedApp) {
    $other = if ($Architecture -eq 'arm64') { 'x64' } else { 'arm64' }
    $otherStage = Join-Path $work $other
    & $PSCommandPath -StageOnly -BuildRoot $BuildRoot -PublishedApp $OtherPublishedApp -OutputDirectory $otherStage
    $payloads[$other] = Join-Path $otherStage 'app'
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $payloads[$other] $names.HostExecutable)).ProductVersion -cne [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $payload $names.HostExecutable)).ProductVersion) { throw 'Setup architectures differ in product revision.' }
}
$payloadResources = @(foreach ($cpu in $payloads.Keys) {
    $archive = Join-Path $work "payload-$cpu.zip"
    $zip = [IO.Compression.ZipFile]::Open($archive,[IO.Compression.ZipArchiveMode]::Create)
    try { foreach ($name in $files) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $payloads[$cpu] $name),$name) } }
    finally { $zip.Dispose() }
    "/resource:$archive,payload-$cpu.zip"
})
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$setup = Join-Path $OutputDirectory (Get-SyncSharkSetupName $version)
if (Test-Path -LiteralPath $setup) { throw 'Setup output already exists; use a new output directory.' }
& $compiler /nologo /target:exe /optimize+ /reference:System.Xml.dll "/out:$setup" @payloadResources "/resource:$(Join-Path $work 'setup.ps1'),setup.ps1" "/resource:$(Join-Path $repository 'Installer/SetupFileSystem.cs'),SetupFileSystem.cs" "/resource:$(Join-Path $repository 'Installer/SetupMessages.cs'),SetupMessages.cs" "/resource:$(Join-Path $repository 'Installer/setup-strings.xml'),setup-strings.xml" "/win32manifest:$(Join-Path $repository 'Installer/setup.manifest')" (Join-Path $repository 'Installer/SyncSharkSetup.cs') (Join-Path $repository 'Installer/SetupMessages.cs')
if ($LASTEXITCODE -ne 0) { throw "Setup compilation failed: $LASTEXITCODE" }
Write-Host "Unsigned setup: $setup. Owner signs this final executable separately. Retained build inputs: $work"
