# Requires Windows; runs under Windows PowerShell 5.1+ for message loading and under pwsh 7.6+ (System.Text.Json, .NET 10+) for the package contract parser.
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

# The packaging host supplies System.Text.Json; the registration adapter still compiles under Windows PowerShell.
function Read-SyncSharkIdentityContract([string]$Path) {
    $options = [System.Text.Json.JsonSerializerOptions]@{AllowDuplicateProperties=$false}
    try { $facts = [System.Text.Json.JsonSerializer]::Deserialize([IO.File]::ReadAllText($Path), [Collections.Generic.Dictionary[string,string]], $options) }
    catch [System.Text.Json.JsonException] { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.contract.flat',@())) }
    if ($null -eq $facts) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.contract.flat',@())) }
    foreach ($field in $facts.GetEnumerator()) {
        if ($field.Key -cnotmatch '\A[A-Za-z]+\z' -or $null -eq $field.Value) { throw ([Massdex.SyncShark.SetupMessages]::Text('explorer.contract.flat',@())) }
    }
    return $facts
}
