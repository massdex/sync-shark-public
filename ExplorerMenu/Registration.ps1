function Get-SyncSharkCurrentFamily([string]$Name,[string]$Publisher) {
    $manager = [Windows.Management.Deployment.PackageManager,Windows.Management.Deployment,ContentType=WindowsRuntime]::new()
    $manager.FindPackagesForUser('', $Name, $Publisher)
}
function Invoke-ExplorerPackage([string]$Operation,[string]$Runtime,[string]$Version,[string]$DesktopExecutable,[string]$PackageSubject,[string]$PublisherSubject,[Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$ProjectionKey,[Parameter(Mandatory)][string]$LauncherName) {
    $packageName = 'Massdex.SyncShark'
    $msix = Join-Path $Runtime 'SyncShark.msix'
    function Find-Family {
        @(Get-SyncSharkCurrentFamily $packageName $PackageSubject) | ForEach-Object {
            if ($_.Id.Name -cne $packageName -or $_.Id.Publisher -cne $PackageSubject) { throw 'Explorer package ownership collision.' }; $_
        }
    }
    $existing = @(Find-Family)
    $legacy = @('HKCU:\Software\Classes\*\shell\Massdex.SyncShark','HKCU:\Software\Classes\Directory\shell\Massdex.SyncShark')
    $marked = @(foreach ($key in $legacy) {
        if (Test-Path -LiteralPath $key) {
            if ((Get-ItemPropertyValue -LiteralPath $key -Name SyncSharkOwner -ErrorAction SilentlyContinue) -cne 'Massdex.SyncShark') { throw 'Explorer menu ownership collision.' }
            $key
        }
    })
    $projection = "HKCU:\$ProjectionKey"
    if ($Operation -in 'Remove','VerifyAbsent') {
        if ($Operation -eq 'Remove') {
            foreach ($pkg in $existing) { Remove-AppxPackage -Package $pkg.Id.FullName -ErrorAction Stop }
            foreach ($key in $marked) { Remove-Item -LiteralPath $key -Recurse -ErrorAction Stop }
            if ((Get-Item -LiteralPath $projection -ErrorAction SilentlyContinue) -and 'LocalRoots' -in (Get-Item -LiteralPath $projection).GetValueNames()) {
                Remove-ItemProperty -LiteralPath $projection -Name LocalRoots -ErrorAction Stop
            }
        }
        if (@(Find-Family).Count -or @($legacy | Where-Object { Test-Path -LiteralPath $_ }).Count -or ((Test-Path -LiteralPath $projection) -and 'LocalRoots' -in (Get-Item -LiteralPath $projection).GetValueNames())) { throw 'Explorer registration remains.' }
        return
    }
    if (Test-Path -LiteralPath (Join-Path $Runtime 'SyncShark.Explorer.dll')) { throw 'A loose external Explorer DLL is not allowed.' }
    $sig = Get-AuthenticodeSignature -LiteralPath $msix
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -cne $PackageSubject) { throw 'Explorer package signer mismatch.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($msix)
    try {
        $reader = [IO.StreamReader]::new($archive.GetEntry('AppxManifest.xml').Open())
        try { [xml]$source = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $identity = $source.Package.Identity
        if ($identity.Name -cne $packageName -or $identity.Publisher -cne $PackageSubject -or $identity.Version -cne "$Version.0" -or $identity.ProcessorArchitecture -cne 'x64' -or $source.Package.Applications.Application.Id -cne 'SyncShark' -or $source.Package.Applications.Application.Executable -cne $LauncherName -or $source.SelectSingleNode('//*[local-name()="AllowExternalContent"]')) { throw 'Unexpected candidate Explorer package identity.' }
        $stream = $archive.GetEntry('SyncShark.Explorer.dll').Open()
        try { $embedded = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
    } finally { $archive.Dispose() }
    $sparse = $existing.Count -eq 1 -and $existing[0].EffectivePath -and $existing[0].EffectivePath.TrimEnd('\') -ine $existing[0].InstalledLocation.Path.TrimEnd('\')
    $current = $existing.Count -eq 1 -and $existing[0].EffectivePath -and !$sparse -and
        [version]::new($existing[0].Id.Version.Major,$existing[0].Id.Version.Minor,$existing[0].Id.Version.Build,$existing[0].Id.Version.Revision) -eq [version]"$Version.0"
    if ($Operation -eq 'Register' -and !$current) {
        if ($sparse) { Remove-AppxPackage -Package $existing[0].Id.FullName -ErrorAction Stop }
        Add-AppxPackage -Path $msix -ErrorAction Stop
    }
    $found = @(Find-Family)
    if ($found.Count -ne 1) { throw 'Expected one registered Explorer package.' }
    $p = $found[0]; $v = $p.Id.Version
    if ("$($v.Major).$($v.Minor).$($v.Build).$($v.Revision)" -ne "$Version.0" -or !$p.EffectivePath -or $p.EffectivePath.TrimEnd('\') -ine $p.InstalledLocation.Path.TrimEnd('\')) { throw 'Explorer version or package root mismatch.' }
    $manifest = Get-AppxPackageManifest -Package $p.Id.FullName -ErrorAction Stop
    if ($manifest.DocumentElement.OuterXml -cne $source.DocumentElement.OuterXml) { throw 'Installed and candidate Explorer manifests differ.' }
    $app = $manifest.Package.Applications.Application
    $cls = @($app.SelectNodes('.//*[local-name()="SurrogateServer"]/*[local-name()="Class"]'))
    $itemTypes = @($app.SelectNodes('.//*[local-name()="ItemType"]'))
    if ($manifest.Package.Identity.Name -cne $packageName -or $manifest.Package.Identity.ProcessorArchitecture -cne 'x64' -or $app.Id -cne 'SyncShark' -or $app.Executable -cne $source.Package.Applications.Application.Executable -or !(Test-Path -LiteralPath (Join-Path $p.EffectivePath $app.Executable) -PathType Leaf) -or !(Test-Path -LiteralPath (Join-Path $Runtime $DesktopExecutable) -PathType Leaf) -or $cls.Count -ne 1 -or $cls[0].Id -ine 'B2251D9A-7803-4F1F-8FE8-CBDA284BD5E9' -or $cls[0].ThreadingModel -cne 'STA' -or $cls[0].Path -cne 'SyncShark.Explorer.dll' -or ($itemTypes.Type -join ',') -cne '*,Directory' -or @($itemTypes | Where-Object { $_.Verb.Clsid -ine $cls[0].Id }).Count) { throw 'Unexpected Explorer manifest or application target.' }
    $dll = Join-Path $p.InstalledLocation.Path $cls[0].Path
    $dllSign = Get-AuthenticodeSignature -LiteralPath $dll
    if ((Get-FileHash -LiteralPath $dll).Hash -cne $embedded -or $dllSign.Status -ne 'Valid' -or $dllSign.SignerCertificate.Subject -cne $PublisherSubject) { throw 'Registered Explorer DLL differs from the signed package.' }
    if ($Operation -eq 'Register') { foreach ($key in $marked) { Remove-Item -LiteralPath $key -Recurse -ErrorAction Stop } }
    if (@($legacy | Where-Object { Test-Path -LiteralPath $_ }).Count) { throw 'Legacy Explorer registration remains.' }
}
