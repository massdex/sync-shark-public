# Requires Windows, PowerShell 7.6 or later (.NET 10) and in-box tools. Release build and verification functions.
#Requires -Version 7.6
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:InstallerFolder = Join-Path (Split-Path $PSScriptRoot) 'Installer'
if (-not ('Massdex.SyncShark.SetupMessages' -as [type])) { Add-Type -Path (Join-Path $script:InstallerFolder 'SetupMessages.cs') -ReferencedAssemblies ([System.Xml.XmlDocument].Assembly.Location) }
[Massdex.SyncShark.SetupMessages]::Load((Join-Path $script:InstallerFolder 'setup-strings.xml'))
Import-Module (Join-Path $script:InstallerFolder 'SyncShark.Registration.psm1') -Scope Local

# A role lists several thumbprints, so an old and a replacement key both verify during a switch. The last one signs today.
function Get-SyncSharkSignerIdentity { Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'SyncShark.SignerIdentity.json') | ConvertFrom-Json }

function Get-SyncSharkSha256([string]$Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Assert-SyncSharkWithin([string]$Root, [string]$Path) {
    $rootPath = (Get-SyncSharkNormalizedPath $Root) + [IO.Path]::DirectorySeparatorChar
    $candidate = Get-SyncSharkNormalizedPath $Path
    if (-not $candidate.StartsWith($rootPath, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path escapes the authorised Sync Shark root: $Path"
    }
}

function Get-SyncSharkTreeManifest([string]$Root) {
    if (-not (Test-Path -LiteralPath $Root -PathType Container)) { return @() }
    @(Get-ChildItem -LiteralPath $Root -Force -File -Recurse | Sort-Object FullName | ForEach-Object {
        [pscustomobject]@{
            path = [IO.Path]::GetRelativePath($Root, $_.FullName).Replace('\', '/')
            length = $_.Length
            sha256 = Get-SyncSharkSha256 $_.FullName
        }
    })
}

function Get-SyncSharkTreeIdentity([string]$Root) {
    Assert-SyncSharkOrdinaryTree $Root
    $json = ConvertTo-Json -InputObject @(Get-SyncSharkTreeManifest $Root) -Depth 5 -Compress
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
        [Text.UTF8Encoding]::new($false).GetBytes($json))).ToLowerInvariant()
}

# Resolve names from this build in isolation, even if the caller loaded another build.
function Get-SyncSharkInstallerNames([string]$BuildRoot) {
    # Read the managed build output; the shipped CLI no longer has loose assemblies.
    $bin = Join-Path $BuildRoot 'desktop-build/bin'
    Assert-SyncSharkOrdinaryTree $bin
    $cli = @(Get-ChildItem -LiteralPath $bin -Filter 'syncshark.dll' -Recurse -File)
    if ($cli.Count -ne 1) { throw 'Expected one built CLI assembly for the installer layout.' }
    $context = [Runtime.Loader.AssemblyLoadContext]::new($null,$true)
    try {
        $core=$context.LoadFromAssemblyPath((Join-Path $cli[0].DirectoryName 'SyncShark.Core.dll'))
        $assembly = $context.LoadFromAssemblyPath($cli[0].FullName)
        $type = $assembly.GetType('SyncShark.Cli.Shared.InstallerNames',$true)
        [pscustomobject]@{ InstalledFiles=[string[]]$type::InstalledFiles;
            DriveMember=$type::DriveMember; DriveFolder=$type::DriveFolder; DriveSource=$type::DriveSource; DesktopExecutable=$type::DesktopExecutable; HostExecutable=$type::HostExecutable;
            EngineFolder=$core.GetType('SyncShark.Core.Contracts.ResourceNames',$true)::EngineFolder; CliExecutable=$type::CliExecutable; ProductFolder=$type::ProductFolder; SetupLockFile=$type::SetupLockFile
            ProgramFolder=$type::ProgramFolder; StagingFolder=$type::StagingFolder; RestartFile=$type::RestartFile
            HostAbsentExitCode=$assembly.GetType('SyncShark.Cli.Shared.CliSyntax',$true)::HostAbsentExitCode }
    } finally { $context.Unload() }
}

# One name for the setup artifact, shared by the setup builder, the release preparer and publication.
function Get-SyncSharkSetupName([string]$Version, [Parameter(Mandatory)][ValidateSet('x64','arm64')][string]$Architecture) { "SyncShark-Setup-v$Version-$Architecture.exe" }

# The built Explorer DLL; its file name is the package's CommandDll, owned by ExplorerMenu/contract.json.
function Get-SyncSharkExplorerDll([string]$Repository, [string]$BuildRoot) {
    Join-Path $BuildRoot ('desktop-build/native/' + (Get-Content -Raw -LiteralPath (Join-Path $Repository 'ExplorerMenu/contract.json') | ConvertFrom-Json).CommandDll)
}

function Initialize-SyncSharkSignatureInspector {
    if ('SyncShark.Release.SignatureInspector' -as [type]) { return }
    Add-Type -AssemblyName System.Security.Cryptography.Pkcs
    $references = [System.Security.Cryptography.Pkcs.SignedCms], [System.Security.Cryptography.X509Certificates.X509Certificate2],
        [System.Collections.CollectionBase], [System.IO.Compression.ZipArchive], [System.Numerics.BigInteger] | ForEach-Object { $_.Assembly.Location }
    Add-Type -ReferencedAssemblies $references -Path (Join-Path $PSScriptRoot 'SignatureInspector.cs')
}

# A test passes its own timestamp root; a release never does.
function Get-SyncSharkSignatureObservation([string]$Path,
    [Security.Cryptography.X509Certificates.X509Certificate2]$TimestampCustomTrustRoot) {
    Initialize-SyncSharkSignatureInspector
    # Check the file/package digest through the Windows SIP, separately from the
    # certificate chain and timestamp CMS. An unrelated UnknownError is never
    # accepted merely because this product's self-issued root is untrusted.
    $integrity = [SyncShark.Release.SignatureInspector]::VerifyFileIntegrity($Path)
    $untrustedRoot = [Convert]::ToUInt32('800b0109', 16) # CERT_E_UNTRUSTEDROOT, winerror.h
    if ($integrity -ne 0 -and $integrity -ne $untrustedRoot) { throw ('Windows signature integrity verification failed: 0x{0:x8}' -f $integrity) }
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    $cert = $signature.SignerCertificate
    $signerStatuses = @()
    if ($cert) {
        $chain = [Security.Cryptography.X509Certificates.X509Chain]::new()
        try {
            $chain.ChainPolicy.RevocationMode = [Security.Cryptography.X509Certificates.X509RevocationMode]::NoCheck
            $null = $chain.Build($cert)
            $signerStatuses = @($chain.ChainStatus | ForEach-Object { $_.Status.ToString() })
        } finally { $chain.Dispose() }
    }
    $timestamp = [SyncShark.Release.SignatureInspector]::InspectTimestamp($Path, $TimestampCustomTrustRoot)
    $rawStatus = $signature.Status.ToString()
    # PowerShell reports this self-issued package as UnknownError on this host
    # even though its independently built signer chain differs only by the
    # expected UntrustedRoot. Normalize that exact observed condition to the
    # explicit NotTrusted decision class; every other UnknownError is
    # rejected by the production policy below.
    $status = if ($rawStatus -ceq 'UnknownError' -and $signerStatuses.Count -eq 1 -and
        $signerStatuses[0] -ceq 'UntrustedRoot') { 'NotTrusted' } else { $rawStatus }
    [pscustomobject]@{
        Status = $status
        RawStatus = $rawStatus
        Thumbprint = if ($cert) { $cert.Thumbprint } else { $null }
        Subject = if ($cert) { $cert.Subject } else { $null }
        Issuer = if ($cert) { $cert.Issuer } else { $null }
        SpkiSha256 = if ($cert) {
            [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
                $cert.PublicKey.ExportSubjectPublicKeyInfo())).ToLowerInvariant()
        } else { $null }
        SignerChainStatuses = $signerStatuses
        Rfc3161Present = $timestamp.Present
        Rfc3161CryptographicallyValid = $timestamp.CryptographicallyValid
        Rfc3161 = $timestamp.IsRfc3161
        TimestampSignatureBound = $timestamp.SignatureBound
        TimestampChainEvaluatedAtTokenTime = $timestamp.ChainEvaluatedAtTokenTime
        TimestampChainValid = $timestamp.ChainValid
        TimestampUtc = $timestamp.TokenTimestampUtc
        TimestampChainStatuses = @($timestamp.ChainStatuses)
    }
}

function Assert-SyncSharkSignatureObservation([object]$Observation, [string[]]$ExpectedThumbprint,
    [string]$ExpectedSubject, [string]$ExpectedIssuer, [string[]]$ExpectedSpkiSha256) {
    if ($Observation.Thumbprint -cnotin $ExpectedThumbprint -or $Observation.Subject -cne $ExpectedSubject -or
        $Observation.Issuer -cne $ExpectedIssuer -or $Observation.SpkiSha256 -cnotin $ExpectedSpkiSha256) {
        throw 'Pinned signer identity mismatch.'
    }
    $signerStatuses = @($Observation.SignerChainStatuses)
    $allowed = $Observation.Status -ceq 'Valid' -and $signerStatuses.Count -eq 0
    if ($Observation.Status -ceq 'NotTrusted' -and $signerStatuses.Count -eq 1 -and
        $signerStatuses[0] -ceq 'UntrustedRoot') { $allowed = $true }
    if (-not $allowed) { throw "Authenticode status is not permitted: $($Observation.Status)" }
    if (-not $Observation.Rfc3161Present -or -not $Observation.Rfc3161CryptographicallyValid -or
        -not $Observation.Rfc3161 -or -not $Observation.TimestampSignatureBound -or
        -not $Observation.TimestampChainEvaluatedAtTokenTime -or
        -not $Observation.TimestampChainValid -or @($Observation.TimestampChainStatuses).Count -ne 0) {
        throw 'A cryptographically valid, signature-bound RFC3161 timestamp with a chain valid at the token time is required.'
    }
}

function Assert-SyncSharkExactPackage([string]$Root, [string]$ManifestPath, [string]$ExpectedManifestSha256,
    [string]$ExpectedVersion, [hashtable]$SignedHashes, [string[]]$ExpectedThumbprint,
    [string]$ExpectedSubject, [string]$ExpectedIssuer, [string[]]$ExpectedSpkiSha256) {
    if ((Get-SyncSharkSha256 $ManifestPath) -cne $ExpectedManifestSha256) { throw 'Package manifest hash mismatch.' }
    Assert-SyncSharkOrdinaryTree $Root
    $manifest = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json -Depth 20
    $executables = @($manifest.members.path | Where-Object { $_ -like '*.exe' })
    if (!$executables.Count -or (Compare-Object $executables @($SignedHashes.Keys) -CaseSensitive)) { throw 'Every packaged executable requires its exact signed pin.' }
    foreach ($name in $SignedHashes.Keys) {
        if ($name -notmatch '^(?:[A-Za-z0-9_-]+/)?[^/\\:]+\.exe$' -or $SignedHashes[$name] -cnotmatch '^[0-9a-f]{64}$') { throw 'Invalid signed executable pin.' }
    }
    $expected = [ordered]@{}
    foreach ($member in $manifest.members) {
        $path = [string]$member.path
        if (-not $path -or [IO.Path]::IsPathRooted($path) -or $path.Contains('\') -or
            @($path.Split('/') | Where-Object { $_ -in @('', '.', '..') }).Count -or $expected.Contains($path)) {
            throw 'The package manifest contains an invalid or duplicate member path.'
        }
        $expected[$path] = if ($SignedHashes.ContainsKey($path)) { $SignedHashes[$path] } else { [string]$member.sha256 }
    }
    foreach ($name in $SignedHashes.Keys) {
        if (-not $expected.Contains($name)) { throw "Signed component is absent from the manifest: $name" }
    }
    $actual = @(Get-ChildItem -LiteralPath $Root -File -Force -Recurse)
    if ($actual.Count -ne $expected.Count) { throw 'Package membership mismatch.' }
    foreach ($file in $actual) {
        $relative = [IO.Path]::GetRelativePath($Root, $file.FullName).Replace('\', '/')
        if (-not $expected.Contains($relative) -or (Get-SyncSharkSha256 $file.FullName) -cne $expected[$relative]) {
            throw "Package identity mismatch: $relative"
        }
    }
    foreach ($name in $SignedHashes.Keys) {
        $path = Join-Path $Root $name
        if ([Diagnostics.FileVersionInfo]::GetVersionInfo($path).ProductVersion -cne $ExpectedVersion) { throw "Product version mismatch: $name" }
        Assert-SyncSharkSignatureObservation (Get-SyncSharkSignatureObservation $path) $ExpectedThumbprint $ExpectedSubject $ExpectedIssuer $ExpectedSpkiSha256
    }
}

Export-ModuleMember -Function Get-SyncSharkSha256, Get-SyncSharkSignerIdentity, Get-SyncSharkInstallerNames, Get-SyncSharkSetupName,
    Get-SyncSharkExplorerDll, Assert-SyncSharkWithin, Assert-SyncSharkOrdinaryTree, Get-SyncSharkTreeManifest, Get-SyncSharkTreeIdentity,
    Get-SyncSharkSignatureObservation, Assert-SyncSharkSignatureObservation, Assert-SyncSharkExactPackage
