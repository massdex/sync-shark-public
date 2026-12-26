# Requires Windows, PowerShell 7.6 or later (.NET 10) and the .NET Framework 4.x C# compiler. Needs no release, network or trust change.
# Checks the decision that a release file is signed by us and timestamped, on files it signs with throwaway certificates.
#Requires -Version 7.6
param([string]$Root = ([IO.Directory]::CreateTempSubdirectory('release-guards-')).FullName)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'SyncShark.Release.psm1') -Force
Add-Type -AssemblyName System.Security.Cryptography.Pkcs
$timestampAttribute = '1.3.6.1.4.1.311.3.3.1' # Authenticode RFC 3161 timestamp.
$tokenContent = '1.2.840.113549.1.9.16.1.4' # id-ct-TSTInfo, RFC 3161.
$signingCertificate = '1.2.840.113549.1.9.16.2.47' # id-aa-signingCertificateV2, RFC 5035.
$sha256 = '2.16.840.1.101.3.4.2.1'
$timestamping = '1.3.6.1.5.5.7.3.8'; $codeSigning = '1.3.6.1.5.5.7.3.3'

function New-Certificate([string]$Subject, [string[]]$Usages, [bool]$CriticalUsage, [DateTimeOffset]$From, [DateTimeOffset]$To, $Issuer) {
    $key = [Security.Cryptography.RSA]::Create(2048)
    $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new($Subject, $key, 'SHA256', [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new(-not $Usages, $false, 0, $true))
    if ($Usages) {
        $oids = [Security.Cryptography.OidCollection]::new()
        foreach ($usage in $Usages) { [void]$oids.Add([Security.Cryptography.Oid]::new($usage)) }
        $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($oids, $CriticalUsage))
    }
    if (-not $Issuer) { return $request.CreateSelfSigned($From, $To) }
    $serial = [Security.Cryptography.RandomNumberGenerator]::GetBytes(16); $serial[0] = $serial[0] -band 0x7f
    [Security.Cryptography.X509Certificates.RSACertificateExtensions]::CopyWithPrivateKey($request.Create($Issuer, $From, $To, $serial), $key)
}

function Get-PeAuthenticodeInfo([string]$Path) {
    $pe = [IO.File]::ReadAllBytes($Path)
    $header = [BitConverter]::ToInt32($pe, 0x3c)
    $optional = $header + 24
    $magic = [BitConverter]::ToUInt16($pe, $optional)
    $directory = $optional + $(if ($magic -eq 0x20b) { 112 } elseif ($magic -eq 0x10b) { 96 } else { throw 'Unsupported PE optional header.' })
    $security = $directory + 32
    $offset = [BitConverter]::ToInt32($pe, $security)
    $size = [BitConverter]::ToInt32($pe, $security + 4)
    $length = [BitConverter]::ToInt32($pe, $offset)
    if ($offset -le 0 -or $size -lt 8 -or $length -lt 8 -or $offset + $size -gt $pe.Length -or $length -gt $size) {
        throw 'Invalid source Authenticode table.'
    }
    $cms = [byte[]]::new($length - 8)
    [Buffer]::BlockCopy($pe, $offset + 8, $cms, 0, $cms.Length)
    [pscustomobject]@{ Bytes = $pe; Security = $security; Offset = $offset; Size = $size; Cms = $cms }
}

function Write-PeAuthenticodeCms([object]$Info, [byte[]]$Cms, [string]$Path) {
    $length = $Cms.Length + 8
    $size = [int](($length + 7) -band -8)
    $tailOffset = $Info.Offset + $Info.Size
    $tailLength = $Info.Bytes.Length - $tailOffset
    $bytes = [byte[]]::new($Info.Offset + $size + $tailLength)
    [Buffer]::BlockCopy($Info.Bytes, 0, $bytes, 0, $Info.Offset)
    [Buffer]::BlockCopy([BitConverter]::GetBytes($length), 0, $bytes, $Info.Offset, 4)
    [Buffer]::BlockCopy($Info.Bytes, $Info.Offset + 4, $bytes, $Info.Offset + 4, 4)
    [Buffer]::BlockCopy($Cms, 0, $bytes, $Info.Offset + 8, $Cms.Length)
    if ($tailLength -gt 0) { [Buffer]::BlockCopy($Info.Bytes, $tailOffset, $bytes, $Info.Offset + $size, $tailLength) }
    [Buffer]::BlockCopy([BitConverter]::GetBytes($Info.Offset), 0, $bytes, $Info.Security, 4)
    [Buffer]::BlockCopy([BitConverter]::GetBytes($size), 0, $bytes, $Info.Security + 4, 4)
    [IO.File]::WriteAllBytes($Path, $bytes)
}

# An RFC 3161 token over the imprint. Fault leaves out or breaks one part of it.
function New-TimestampToken([byte[]]$Imprint, [DateTimeOffset]$Time, $Signer, $Issuer, [string]$Fault) {
    $info = [Formats.Asn1.AsnWriter]::new('DER')
    [void]$info.PushSequence()
    if ($Fault -cne 'missing-version') { $info.WriteInteger($(if ($Fault -ceq 'wrong-version') { 2 } else { 1 })) }
    $info.WriteObjectIdentifier('1.2.3.4')
    [void]$info.PushSequence()
    [void]$info.PushSequence(); $info.WriteObjectIdentifier($sha256); $info.WriteNull(); $info.PopSequence()
    $info.WriteOctetString($Imprint)
    $info.PopSequence()
    if ($Fault -cne 'missing-serial') { $info.WriteInteger(1) }
    if ($Fault -cne 'missing-gentime') { $info.WriteGeneralizedTime($Time) }
    if ($Fault -ceq 'trailing-tstinfo') { $info.WriteNull() }
    $info.PopSequence()
    $type = if ($Fault -ceq 'non-rfc3161') { '1.2.840.113549.1.7.1' } else { $tokenContent }
    $token = [Security.Cryptography.Pkcs.SignedCms]::new([Security.Cryptography.Pkcs.ContentInfo]::new([Security.Cryptography.Oid]::new($type), $info.Encode()), $false)
    $cms = [Security.Cryptography.Pkcs.CmsSigner]::new($Signer)
    $cms.IncludeOption = 'EndCertOnly'; $cms.DigestAlgorithm = [Security.Cryptography.Oid]::new($sha256)
    if ($Fault -cne 'absent-ess') {
        $hash = [Security.Cryptography.SHA256]::HashData($Signer.RawData)
        if ($Fault -ceq 'ess-mismatch') { $hash[0] = $hash[0] -bxor 0xff }
        $ess = [Formats.Asn1.AsnWriter]::new('DER')
        foreach ($level in 1..3) { [void]$ess.PushSequence() }
        $ess.WriteOctetString($hash)
        foreach ($level in 1..3) { $ess.PopSequence() }
        [void]$cms.SignedAttributes.Add([Security.Cryptography.AsnEncodedData]::new([Security.Cryptography.Oid]::new($signingCertificate), $ess.Encode()))
    }
    $token.ComputeSignature($cms)
    if ($Issuer) { $token.AddCertificate($Issuer) }
    , $token.Encode()
}

# A copy of the signed program whose signature carries the given timestamp values.
function New-StampedFile([string]$Name, [scriptblock]$Tokens) {
    $info = Get-PeAuthenticodeInfo $program
    $cms = [Security.Cryptography.Pkcs.SignedCms]::new(); $cms.Decode($info.Cms)
    $primary = $cms.SignerInfos[0]
    foreach ($token in & $Tokens ([Security.Cryptography.SHA256]::HashData($primary.GetSignature()))) {
        $primary.AddUnsignedAttribute([Security.Cryptography.AsnEncodedData]::new([Security.Cryptography.Oid]::new($timestampAttribute), [byte[]]$token))
    }
    $path = Join-Path $Root ($Name + '.exe')
    Write-PeAuthenticodeCms $info $cms.Encode() $path
    $path
}
# Some Windows versions refuse a broken timestamp together with its file, before our own parser is asked. The file is refused then
# as well, and the parser is asked directly, so each check still demands its judgement.
function Get-Observation([string]$Path, $Root) {
    try { return Get-SyncSharkSignatureObservation $Path $Root } catch {
        if ($_.Exception.Message -notlike 'Windows signature integrity verification failed*') { throw }
    }
    $stamp = [SyncShark.Release.SignatureInspector]::InspectTimestamp($Path, $Root)
    [pscustomobject]@{
        Status = 'RefusedByWindows'; Rfc3161Present = $stamp.Present; Rfc3161CryptographicallyValid = $stamp.CryptographicallyValid; Rfc3161 = $stamp.IsRfc3161
        TimestampSignatureBound = $stamp.SignatureBound; TimestampChainEvaluatedAtTokenTime = $stamp.ChainEvaluatedAtTokenTime; TimestampChainValid = $stamp.ChainValid
    }
}
function Test-Allowed($Observation) {
    try { Assert-SyncSharkSignatureObservation $Observation $pins.Thumbprint $pins.Subject $pins.Subject $pins.Spki; $true } catch { $false }
}

# The decision itself, on every single fact it depends on.
$pins = @{ Thumbprint = 'A' * 40; Subject = 'CN=Fixture'; Spki = '1' * 64 }
function Assert-Decision([string]$Case, [scriptblock]$Change, [bool]$Expected) {
    $observation = [pscustomobject]@{
        Status = 'Valid'; Thumbprint = $pins.Thumbprint; Subject = $pins.Subject; Issuer = $pins.Subject; SpkiSha256 = $pins.Spki; SignerChainStatuses = @()
        Rfc3161Present = $true; Rfc3161CryptographicallyValid = $true; Rfc3161 = $true; TimestampSignatureBound = $true
        TimestampChainEvaluatedAtTokenTime = $true; TimestampChainValid = $true; TimestampChainStatuses = @()
    }
    & $Change $observation
    if ((Test-Allowed $observation) -ne $Expected) { throw "Wrong signature decision: $Case" }
}
Assert-Decision 'valid' {} $true
Assert-Decision 'nottrusted-isolated-untrustedroot' { param($x) $x.Status = 'NotTrusted'; $x.SignerChainStatuses = @('UntrustedRoot') } $true
foreach ($status in @('UnknownError', 'NotSigned', 'HashMismatch', 'NotSupportedFileFormat', 'Incompatible')) {
    Assert-Decision ("status-$status") { param($x) $x.Status = $status }.GetNewClosure() $false
}
Assert-Decision 'nottrusted-no-chain-status' { param($x) $x.Status = 'NotTrusted'; $x.SignerChainStatuses = @() } $false
Assert-Decision 'nottrusted-additional-chain-status' { param($x) $x.Status = 'NotTrusted'; $x.SignerChainStatuses = @('UntrustedRoot', 'NotTimeValid') } $false
foreach ($property in @('Thumbprint', 'Subject', 'Issuer', 'SpkiSha256')) {
    Assert-Decision ("pin-$property") { param($x) $x.$property = 'mismatch' }.GetNewClosure() $false
}
foreach ($property in @('Rfc3161Present', 'Rfc3161CryptographicallyValid', 'Rfc3161', 'TimestampSignatureBound', 'TimestampChainEvaluatedAtTokenTime', 'TimestampChainValid')) {
    Assert-Decision ("timestamp-$property-false") { param($x) $x.$property = $false }.GetNewClosure() $false
}
Assert-Decision 'timestamp-additional-chain-status' { param($x) $x.TimestampChainStatuses = @('NotTimeValid') } $false


# The same decision on real files.
$now = [DateTimeOffset]::UtcNow
$source = Join-Path $Root 'program.cs'; [IO.File]::WriteAllText($source, 'class Program { static void Main() { } }')
$program = Join-Path $Root 'program.exe'
& (Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe') /nologo "/out:$program" $source
if ($LASTEXITCODE) { throw 'Fixture compilation failed.' }
# Windows signs only with a key it can open by name, so the certificate goes through a key container that Dispose removes.
$memory = New-Certificate 'CN=Release Guard Signer' @($codeSigning) $true $now.AddDays(-1) $now.AddDays(1)
$signer = [Security.Cryptography.X509Certificates.X509CertificateLoader]::LoadPkcs12($memory.Export('Pfx'), $null)
try { $null = Set-AuthenticodeSignature -LiteralPath $program -Certificate $signer -HashAlgorithm SHA256 } finally { $memory.Dispose() }
$pins = @{ Thumbprint = $signer.Thumbprint; Subject = $signer.Subject; Spki = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($signer.PublicKey.ExportSubjectPublicKeyInfo())).ToLowerInvariant() }

# Present, cryptographically valid, RFC 3161, bound to the signature, evaluated at token time, trusted chain.
$expected = [ordered]@{
    'missing' = '000000'
    'malformed' = '100000'
    'tampered' = '100000'
    'non-rfc3161' = '100000'
    'missing-version' = '100000'
    'wrong-version' = '110000'
    'missing-serial' = '100000'
    'missing-gentime' = '100000'
    'trailing-tstinfo' = '100000'
    'absent-ess' = '100000'
    'ess-mismatch' = '100000'
    'absent-eku' = '100000'
    'wrong-eku' = '100000'
    'noncritical-eku' = '100000'
    'multiple-eku' = '111100'
    'binding' = '111000'
    'chain' = '111110'
}
foreach ($case in $expected.Keys) {
    $path = New-StampedFile $case {
        param([byte[]]$imprint)
        if ($case -ceq 'missing') { return }
        if ($case -ceq 'malformed') { return , [byte[]](0x30, 0x01, 0x00) }
        if ($case -ceq 'binding') { $imprint[0] = $imprint[0] -bxor 0xff }
        $usages = switch ($case) { 'absent-eku' { @() } 'wrong-eku' { @($codeSigning) } 'multiple-eku' { @($timestamping, $codeSigning) } default { @($timestamping) } }
        $stamper = New-Certificate 'CN=Fixture Timestamp' $usages ($case -cne 'noncritical-eku') $now.AddDays(-1) $now.AddDays(1)
        $token = New-TimestampToken $imprint $now $stamper $null $case
        if ($case -ceq 'tampered') { $token[-1] = $token[-1] -bxor 0xff }
        , $token
    }
    $seen = Get-Observation $path
    $flags = @($seen.Rfc3161Present, $seen.Rfc3161CryptographicallyValid, $seen.Rfc3161, $seen.TimestampSignatureBound, $seen.TimestampChainEvaluatedAtTokenTime, $seen.TimestampChainValid | ForEach-Object { [int]$_ }) -join ''
    if ($flags -cne $expected[$case]) { throw "Timestamp parser: $case gave $flags instead of $($expected[$case])." }
    if (Test-Allowed $seen) { throw "Accepted a file with a $case timestamp." }
}

# A chain counts at the token's time: a stamp made while the certificate was valid stays good, one made outside does not.
$authority = New-Certificate 'CN=Fixture Timestamp Root' @() $true ([DateTimeOffset]'2018-01-01Z') ([DateTimeOffset]'2035-01-01Z')
$stamped = [DateTimeOffset]'2019-06-01T12:00:00Z'
$chained = [ordered]@{
    'valid-then' = @{ From = '2019-01-01Z'; To = '2020-01-01Z'; Allowed = $true }
    'not-valid-then' = @{ From = '2020-01-02Z'; To = '2021-01-01Z'; Allowed = $false }
    'two-usages' = @{ From = '2019-01-01Z'; To = '2020-01-01Z'; Usages = @($timestamping, $codeSigning); Allowed = $false }
    'extra-value' = @{ From = '2019-01-01Z'; To = '2020-01-01Z'; Extra = [byte[]](0x05, 0x00); Allowed = $false }
    'value-behind' = @{ From = '2019-01-01Z'; To = '2020-01-01Z'; Behind = [byte[]](0x05, 0x00); Allowed = $false }
}
foreach ($name in $chained.Keys) {
    $case = $chained[$name]
    $path = New-StampedFile $name {
        param([byte[]]$imprint)
        $usages = if ($case.ContainsKey('Usages')) { $case.Usages } else { @($timestamping) }
        $stamper = New-Certificate 'CN=Fixture Timestamp' $usages $true ([DateTimeOffset]$case.From) ([DateTimeOffset]$case.To) $authority
        $script:token = New-TimestampToken $imprint $stamped $stamper $authority ''
        , $script:token
        foreach ($part in 'Extra', 'Behind') { if ($case.ContainsKey($part)) { , $case.$part } }
    }
    if ($case.ContainsKey('Behind')) {
        # DER sorts the second value first; put it behind the token.
        $tokenText = [Convert]::ToHexString($script:token); $behind = [Convert]::ToHexString($case.Behind)
        $text = [Convert]::ToHexString([IO.File]::ReadAllBytes($path)); $moved = $text.Replace($behind + $tokenText, $tokenText + $behind)
        if ($moved -ceq $text) { throw 'The second value was not moved behind the token.' }
        [IO.File]::WriteAllBytes($path, [Convert]::FromHexString($moved))
    }
    $seen = Get-Observation $path $authority
    if ($seen.Status -ceq 'RefusedByWindows' -and $seen.TimestampChainValid) { throw "Our parser accepted the $name timestamp." }
    if ((Test-Allowed $seen) -ne $case.Allowed) { throw "Wrong decision for the $name timestamp: $($seen | ConvertTo-Json -Compress)" }
}
# Bytes behind the token inside its one value cannot stand in a file: they read as a second value, which is refused above.
'Not proven: a token followed by bytes inside its own value; no file can hold one, so InspectTimestamp never meets it.'
# A changed byte is refused before any signer is looked at.
$changed = [IO.File]::ReadAllBytes((Join-Path $Root 'valid-then.exe')); $changed[0x200] = $changed[0x200] -bxor 0xff
$path = Join-Path $Root 'changed.exe'; [IO.File]::WriteAllBytes($path, $changed)
try { $null = Get-SyncSharkSignatureObservation $path $authority; $refused = $false } catch { $refused = $_.Exception.Message -like 'Windows signature integrity verification failed*' }
if (-not $refused) { throw 'Accepted a changed file.' }
$signer.Dispose()

# Release metadata: exact versions, and never a release that is not newer.
. (Join-Path $PSScriptRoot 'SyncShark.ReleaseMetadata.ps1')
$revision = 'a' * 40; $tree = 'c' * 64
if ((New-SyncSharkReleaseMetadata '1.2.4' $revision "1.2.3+$revision" $tree).ProductVersion -cne "1.2.4+$revision") { throw 'Wrong product version.' }
foreach ($wrong in @('1.2.3', "1.2.3+$revision", $tree), @('1.2.4', '1.2.3', $tree), @('1.2.4', "1.2.3+$revision", 'foreign'), @('1.2.65536', "1.2.3+$revision", $tree)) {
    try { $null = New-SyncSharkReleaseMetadata $wrong[0] $revision $wrong[1] $wrong[2] } catch { continue }
    throw "Accepted release metadata: $wrong"
}
'PASS Signature decision, timestamp parser and release metadata.'
