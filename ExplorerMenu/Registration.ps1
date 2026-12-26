# Requires Windows and in-box cmdlets. Its tests dot-source it under Windows PowerShell 5.1; tools/Build-SyncSharkSetup.ps1 puts it
# in front of Installer/SyncShark.Registration.psm1, whose registration facts every function here takes.
function Get-SyncSharkCurrentFamily([string]$Name, [string]$Publisher) {
    $manager = [Windows.Management.Deployment.PackageManager,Windows.Management.Deployment,ContentType=WindowsRuntime]::new()
    $manager.FindPackagesForUser('', $Name, $Publisher)
}

# True when the only fault is that Windows does not trust the certificate; a changed file has another status.
function Test-ExplorerUntrustedRoot($Signature) {
    if ($Signature.Status -notin 'NotTrusted', 'UnknownError') { return $false }
    $chain = [Security.Cryptography.X509Certificates.X509Chain]::new()
    try {
        $chain.ChainPolicy.RevocationMode = 'NoCheck'
        $null = $chain.Build($Signature.SignerCertificate)
        return (@($chain.ChainStatus | ForEach-Object { $_.Status }) -join ',') -eq 'UntrustedRoot'
    } finally { $chain.Dispose() }
}

# The file's certificate when Windows does not trust it, and nothing when it does. Any other signer or fault is refused.
function Get-ExplorerUntrustedCertificate([string]$Path, $Signer) {
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    $certificate = $signature.SignerCertificate
    if ($certificate -and $certificate.Subject -ceq $Signer.subject -and $certificate.Thumbprint -ceq $Signer.thumbprint) {
        if ($signature.Status -eq 'Valid') { return }
        if (Test-ExplorerUntrustedRoot $signature) { return $certificate }
    }
    throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.signer', [object[]]@()))
}

# What the package beside the program declares, or nothing when Windows does not trust its certificate: Windows would refuse
# to install it, and Sync Shark works without the Explorer menu.
function Read-ExplorerCandidate([string]$Runtime, [string]$Version, $Facts) {
    $contract = $Facts.contract
    if (Test-Path -LiteralPath (Join-Path $Runtime $contract.CommandDll)) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.loose', [object[]]@())) }
    $file = Join-Path $Runtime $Facts.packageFile
    if (Get-ExplorerUntrustedCertificate $file $Facts.package) { return }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($file)
    try {
        $reader = [IO.StreamReader]::new($archive.GetEntry('AppxManifest.xml').Open())
        try { [xml]$manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $identity = $manifest.Package.Identity
        $app = $manifest.Package.Applications.Application
        if ($identity.Name -cne $contract.PackageName -or $identity.Publisher -cne $Facts.package.subject -or $identity.Version -cne "$Version.0" -or
            $identity.ProcessorArchitecture -cnotin 'x64', 'arm64' -or $app.Id -cne $contract.AppId -or $app.Executable -cne $Facts.launcher -or
            $manifest.SelectSingleNode('//*[local-name()="AllowExternalContent"]')) {
            throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.candidate', [object[]]@()))
        }
        $stream = $archive.GetEntry($contract.CommandDll).Open()
        try { $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
    } finally { $archive.Dispose() }
    [pscustomobject]@{ Manifest = $manifest; CommandHash = $hash }
}

function Get-ExplorerFamily($Facts) {
    foreach ($package in Get-SyncSharkCurrentFamily $Facts.contract.PackageName $Facts.package.subject) {
        if ($package.Id.Name -cne $Facts.contract.PackageName -or $package.Id.Publisher -cne $Facts.package.subject) {
            throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.package.collision', [object[]]@()))
        }
        $package
    }
}

# The menu keys that versions before the package wrote and that still exist. Another product's key is refused.
function Get-ExplorerLegacyKeys($Facts) {
    $product = $Facts.contract.PackageName
    foreach ($key in "HKCU:\Software\Classes\*\shell\$product", "HKCU:\Software\Classes\Directory\shell\$product") {
        if (-not (Test-Path -LiteralPath $key)) { continue }
        if ((Get-ItemPropertyValue -LiteralPath $key -Name SyncSharkOwner -ErrorAction SilentlyContinue) -cne $product) {
            throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.menu.collision', [object[]]@()))
        }
        $key
    }
}

function Test-ExplorerProjection($Facts) {
    $key = "HKCU:\$($Facts.contract.ProjectionKey)"
    return (Test-Path -LiteralPath $key) -and $Facts.contract.RootsValue -in (Get-Item -LiteralPath $key).GetValueNames()
}

# A sparse package takes its files from outside the package folder.
function Test-ExplorerSparse($Package) {
    return $Package.EffectivePath -and $Package.EffectivePath.TrimEnd('\') -ine $Package.InstalledLocation.Path.TrimEnd('\')
}

function Get-ExplorerVersion($Package) {
    $version = $Package.Id.Version
    return "$($version.Major).$($version.Minor).$($version.Build).$($version.Revision)"
}

function Register-ExplorerPackage([string]$Runtime, [string]$Version, [string]$DesktopExecutable, $Facts, $Candidate) {
    $legacy = @(Get-ExplorerLegacyKeys $Facts)
    if (-not $Candidate) { $Candidate = Read-ExplorerCandidate $Runtime $Version $Facts }
    if (-not $Candidate) { return }
    $existing = @(Get-ExplorerFamily $Facts)
    $single = if ($existing.Count -eq 1) { $existing[0] }
    $sparse = $single -and (Test-ExplorerSparse $single)
    if (-not $single -or $sparse -or -not $single.EffectivePath -or (Get-ExplorerVersion $single) -ne "$Version.0") {
        if ($sparse) { Remove-AppxPackage -Package $single.Id.FullName -ErrorAction Stop }
        Add-AppxPackage -Path (Join-Path $Runtime $Facts.packageFile) -ForceTargetApplicationShutdown -ErrorAction Stop
    }
    Assert-ExplorerRegistration $Runtime $Version $DesktopExecutable $Facts $Candidate
    foreach ($key in $legacy) { Remove-Item -LiteralPath $key -Recurse -ErrorAction Stop }
}

function Assert-ExplorerPackage([string]$Runtime, [string]$Version, [string]$DesktopExecutable, $Facts, $Candidate) {
    if (-not $Candidate) { $Candidate = Read-ExplorerCandidate $Runtime $Version $Facts }
    if (-not $Candidate) { return }
    Assert-ExplorerRegistration $Runtime $Version $DesktopExecutable $Facts $Candidate
    if (@(Get-ExplorerLegacyKeys $Facts).Count) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.legacy', [object[]]@())) }
}

# Proves that the one registered package is the candidate. The candidate's signature is checked, so equal bytes need no second one.
function Assert-ExplorerRegistration([string]$Runtime, [string]$Version, [string]$DesktopExecutable, $Facts, $Candidate) {
    $found = @(Get-ExplorerFamily $Facts)
    if ($found.Count -ne 1) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.count', [object[]]@())) }
    $package = $found[0]; $contract = $Facts.contract
    if ((Get-ExplorerVersion $package) -ne "$Version.0" -or -not $package.EffectivePath -or (Test-ExplorerSparse $package)) {
        throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.version', [object[]]@()))
    }
    $manifest = Get-AppxPackageManifest -Package $package.Id.FullName -ErrorAction Stop
    if ($manifest.DocumentElement.OuterXml -cne $Candidate.Manifest.DocumentElement.OuterXml) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.manifest.differs', [object[]]@())) }
    $app = $manifest.Package.Applications.Application
    $class = @($app.SelectNodes('.//*[local-name()="SurrogateServer"]/*[local-name()="Class"]'))
    $itemTypes = @($app.SelectNodes('.//*[local-name()="ItemType"]'))
    if (-not (Test-Path -LiteralPath (Join-Path $package.EffectivePath $app.Executable) -PathType Leaf) -or
        -not (Test-Path -LiteralPath (Join-Path $Runtime $DesktopExecutable) -PathType Leaf) -or
        $class.Count -ne 1 -or $class[0].Id -ine $contract.ClassId -or $class[0].ThreadingModel -cne 'STA' -or $class[0].Path -cne $contract.CommandDll -or
        ($itemTypes.Type -join ',') -cne '*,Directory' -or @($itemTypes | Where-Object { $_.Verb.Clsid -ine $class[0].Id }).Count) {
        throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.manifest.unexpected', [object[]]@()))
    }
    $command = Join-Path $package.InstalledLocation.Path $class[0].Path
    if ((Get-FileHash -LiteralPath $command -Algorithm SHA256).Hash -cne $Candidate.CommandHash) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.dll', [object[]]@())) }
}

function Remove-ExplorerPackage($Facts) {
    $legacy = @(Get-ExplorerLegacyKeys $Facts)
    foreach ($package in @(Get-ExplorerFamily $Facts)) { Remove-AppxPackage -Package $package.Id.FullName -ErrorAction Stop }
    foreach ($key in $legacy) { Remove-Item -LiteralPath $key -Recurse -ErrorAction Stop }
    if (Test-ExplorerProjection $Facts) { Remove-ItemProperty -LiteralPath "HKCU:\$($Facts.contract.ProjectionKey)" -Name $Facts.contract.RootsValue -ErrorAction Stop }
    Assert-ExplorerAbsent $Facts
}

function Assert-ExplorerAbsent($Facts) {
    if (@(Get-ExplorerFamily $Facts).Count -or @(Get-ExplorerLegacyKeys $Facts).Count -or (Test-ExplorerProjection $Facts)) {
        throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.remains', [object[]]@()))
    }
}
