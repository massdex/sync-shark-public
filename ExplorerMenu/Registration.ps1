# Requires Windows; inlined into the Windows PowerShell 5.1 setup runtime and dot-sourced by its PowerShell 7 tests; in-box cmdlets only.
function Get-SyncSharkCurrentFamily([string]$Name,[string]$Publisher) {
    $manager = [Windows.Management.Deployment.PackageManager,Windows.Management.Deployment,ContentType=WindowsRuntime]::new()
    $manager.FindPackagesForUser('', $Name, $Publisher)
}
function Read-ExplorerCandidate($Runtime,$Version,$PackageSubject,$PackageThumbprint,$Contract,$LauncherName) {
    $msix = Join-Path $Runtime 'SyncShark.msix'; $packageName = $Contract.PackageName
    if (Test-Path -LiteralPath (Join-Path $Runtime $Contract.CommandDll)) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.loose',[object[]]@())) }
    $sig = Get-AuthenticodeSignature -LiteralPath $msix
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -cne $PackageSubject -or $sig.SignerCertificate.Thumbprint -cne $PackageThumbprint) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.signer',[object[]]@())) }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($msix)
    try {
        $reader = [IO.StreamReader]::new($archive.GetEntry('AppxManifest.xml').Open())
        try { [xml]$source = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $identity = $source.Package.Identity
        if ($identity.Name -cne $packageName -or $identity.Publisher -cne $PackageSubject -or $identity.Version -cne "$Version.0" -or $identity.ProcessorArchitecture -cnotin 'x64','arm64' -or $source.Package.Applications.Application.Id -cne $Contract.AppId -or $source.Package.Applications.Application.Executable -cne $LauncherName -or $source.SelectSingleNode('//*[local-name()="AllowExternalContent"]')) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.candidate',[object[]]@())) }
        $stream = $archive.GetEntry($Contract.CommandDll).Open()
        try { $embedded = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
    } finally { $archive.Dispose() }
    [pscustomobject]@{Manifest=$source;CommandHash=$embedded}
}
function Invoke-ExplorerPackage([string]$Operation,[string]$Runtime,[string]$Version,[string]$DesktopExecutable,[string]$PackageSubject,[string]$PublisherSubject,[Parameter(Mandatory)][ValidateScript({ $_.ProjectionKey -and $_.RootsValue -and $_.PackageName -and $_.AppId -and $_.ClassId -and $_.CommandDll })]$Contract,[Parameter(Mandatory)][string]$LauncherName,[Parameter(Mandatory)][string]$PackageThumbprint,$Candidate) {
    $packageName = $Contract.PackageName
    $msix = Join-Path $Runtime 'SyncShark.msix'
    if ($Operation -eq 'Candidate') { return Read-ExplorerCandidate $Runtime $Version $PackageSubject $PackageThumbprint $Contract $LauncherName }
    function Find-Family {
        @(Get-SyncSharkCurrentFamily $packageName $PackageSubject) | ForEach-Object {
            if ($_.Id.Name -cne $packageName -or $_.Id.Publisher -cne $PackageSubject) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.package.collision',[object[]]@())) }; $_
        }
    }
    $existing = @(Find-Family)
    $legacy = @('HKCU:\Software\Classes\*\shell\Massdex.SyncShark','HKCU:\Software\Classes\Directory\shell\Massdex.SyncShark')
    $marked = @(foreach ($key in $legacy) {
        if (Test-Path -LiteralPath $key) {
            if ((Get-ItemPropertyValue -LiteralPath $key -Name SyncSharkOwner -ErrorAction SilentlyContinue) -cne 'Massdex.SyncShark') { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.menu.collision',[object[]]@())) }
            $key
        }
    })
    $projection = "HKCU:\$($Contract.ProjectionKey)"
    if ($Operation -in 'Remove','VerifyAbsent') {
        if ($Operation -eq 'Remove') {
            foreach ($pkg in $existing) { Remove-AppxPackage -Package $pkg.Id.FullName -ErrorAction Stop }
            foreach ($key in $marked) { Remove-Item -LiteralPath $key -Recurse -ErrorAction Stop }
            if ((Get-Item -LiteralPath $projection -ErrorAction SilentlyContinue) -and $Contract.RootsValue -in (Get-Item -LiteralPath $projection).GetValueNames()) {
                Remove-ItemProperty -LiteralPath $projection -Name $Contract.RootsValue -ErrorAction Stop
            }
        }
        if (@(Find-Family).Count -or @($legacy | Where-Object { Test-Path -LiteralPath $_ }).Count -or ((Test-Path -LiteralPath $projection) -and $Contract.RootsValue -in (Get-Item -LiteralPath $projection).GetValueNames())) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.remains',[object[]]@())) }
        return
    }
    if (!$Candidate) { $Candidate = Read-ExplorerCandidate $Runtime $Version $PackageSubject $PackageThumbprint $Contract $LauncherName }
    $source = $Candidate.Manifest; $embedded = $Candidate.CommandHash
    $sparse = $existing.Count -eq 1 -and $existing[0].EffectivePath -and $existing[0].EffectivePath.TrimEnd('\') -ine $existing[0].InstalledLocation.Path.TrimEnd('\')
    $current = $existing.Count -eq 1 -and $existing[0].EffectivePath -and !$sparse -and
        [version]::new($existing[0].Id.Version.Major,$existing[0].Id.Version.Minor,$existing[0].Id.Version.Build,$existing[0].Id.Version.Revision) -eq [version]"$Version.0"
    if ($Operation -eq 'Register' -and !$current) {
        if ($sparse) { Remove-AppxPackage -Package $existing[0].Id.FullName -ErrorAction Stop }
        Add-AppxPackage -Path $msix -ForceTargetApplicationShutdown -ErrorAction Stop
    }
    $found = @(Find-Family)
    if ($found.Count -ne 1) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.count',[object[]]@())) }
    $p = $found[0]; $v = $p.Id.Version
    if ("$($v.Major).$($v.Minor).$($v.Build).$($v.Revision)" -ne "$Version.0" -or !$p.EffectivePath -or $p.EffectivePath.TrimEnd('\') -ine $p.InstalledLocation.Path.TrimEnd('\')) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.version',[object[]]@())) }
    $manifest = Get-AppxPackageManifest -Package $p.Id.FullName -ErrorAction Stop
    if ($manifest.DocumentElement.OuterXml -cne $source.DocumentElement.OuterXml) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.manifest.differs',[object[]]@())) }
    $app = $manifest.Package.Applications.Application
    $cls = @($app.SelectNodes('.//*[local-name()="SurrogateServer"]/*[local-name()="Class"]'))
    $itemTypes = @($app.SelectNodes('.//*[local-name()="ItemType"]'))
    if ($manifest.Package.Identity.Name -cne $packageName -or $app.Id -cne $Contract.AppId -or $app.Executable -cne $source.Package.Applications.Application.Executable -or !(Test-Path -LiteralPath (Join-Path $p.EffectivePath $app.Executable) -PathType Leaf) -or !(Test-Path -LiteralPath (Join-Path $Runtime $DesktopExecutable) -PathType Leaf) -or $cls.Count -ne 1 -or $cls[0].Id -ine $Contract.ClassId -or $cls[0].ThreadingModel -cne 'STA' -or $cls[0].Path -cne $Contract.CommandDll -or ($itemTypes.Type -join ',') -cne '*,Directory' -or @($itemTypes | Where-Object { $_.Verb.Clsid -ine $cls[0].Id }).Count) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.manifest.unexpected',[object[]]@())) }
    $dll = Join-Path $p.InstalledLocation.Path $cls[0].Path
    $dllSign = Get-AuthenticodeSignature -LiteralPath $dll
    if ((Get-FileHash -LiteralPath $dll).Hash -cne $embedded -or $dllSign.Status -ne 'Valid' -or $dllSign.SignerCertificate.Subject -cne $PublisherSubject) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.dll',[object[]]@())) }
    if ($Operation -eq 'Register') { foreach ($key in $marked) { Remove-Item -LiteralPath $key -Recurse -ErrorAction Stop } }
    if (@($legacy | Where-Object { Test-Path -LiteralPath $_ }).Count) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.legacy',[object[]]@())) }
}
