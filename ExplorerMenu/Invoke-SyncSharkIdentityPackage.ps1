if (-not ('Massdex.SyncShark.SetupMessages' -as [type])) { Add-Type -Path (Join-Path (Split-Path $PSScriptRoot) 'Installer/SetupMessages.cs') -ReferencedAssemblies ([System.Xml.XmlDocument].Assembly.Location) }
[Massdex.SyncShark.SetupMessages]::Load((Join-Path (Split-Path $PSScriptRoot) 'Installer/setup-strings.xml'))

$packageText = [Func[string,[object[]],string]]{ param($key,$values) [Massdex.SyncShark.SetupMessages]::Text($key,$values) }

function Invoke-SyncSharkIdentityPackage([scriptblock]$Call) {
    try { & $Call } catch {
        $key = $_.Exception.GetBaseException().Message
        if ($key -cmatch '^explorer\.[a-z.]+$') { throw ([Massdex.SyncShark.SetupMessages]::Text($key,[object[]]@())) }
        throw
    }
}
