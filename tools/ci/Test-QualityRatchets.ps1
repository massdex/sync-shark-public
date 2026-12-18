# Requires: PowerShell 7 with Roslyn, Python 3.10+, git; any OS. No workload or network needed.
$ErrorActionPreference = 'Stop'
$fixture = [IO.Directory]::CreateTempSubdirectory('quality-ratchet-').FullName
try {
    git -C $fixture init -q
    if ($LASTEXITCODE) { throw 'Cannot initialize fixture.' }
    Copy-Item "$PSScriptRoot/../../Directory.Build.props" $fixture
    Set-Content "$fixture/SyncShark.sln" 'Project("{fixture}") = "Example", "Example.csproj", "{fixture}"'
    Set-Content "$fixture/Example.csproj" '<Project><PropertyGroup><TargetFramework>fixture</TargetFramework></PropertyGroup></Project>'
    $source = @('namespace Contracts;', 'public enum Policy { First }', 'public class Api {',
        '    public const int Limit = 1;', '    public static int StaticField;', '    public event System.Action Changed;',
        '    public Api() {}', '    public int Count { get; }', '    public void Run(int input) {}', '}')
    Set-Content "$fixture/Api.cs" $source
    $capture = [IO.Directory]::CreateDirectory("$fixture/capture").FullName
    $xml = "$capture/Example.fixture.xml"
    Set-Content $xml '<doc><members><member name="M:Api.Run"><inheritdoc/></member></members></doc>'
    $log = "$capture/Example.fixture.sarif"
    [IO.File]::WriteAllText("$log.defines",'')
    function New-Warning($line,$word,$symbol,$rule='CS1591') {
        @{ ruleId=$rule; message=@{text="Missing documentation for '$symbol'"}; locations=@(@{physicalLocation=@{
            artifactLocation=@{uri=([Uri]::new("$fixture/Api.cs")).AbsoluteUri}; region=@{startLine=$line;startColumn=$source[$line-1].IndexOf($word)+1}
        }}) }
    }
    $warnings = @((New-Warning 2 Policy Policy), (New-Warning 2 First 'Policy.First'), (New-Warning 4 Limit 'Api.Limit'),
        (New-Warning 5 StaticField 'Api.StaticField'),(New-Warning 6 Changed 'Api.Changed'),(New-Warning 7 Api 'Api.Api()'),
        (New-Warning 8 Count 'Api.Count'),(New-Warning 9 Run 'Api.Run(int)'))
    function Write-Report($results) { @{version='2.1.0';runs=@(@{results=@($results)})} | ConvertTo-Json -Depth 12 | Set-Content $log }
    function Read-Sites { & "$PSScriptRoot/Get-DocDiagnostics.ps1" -Root $fixture -Reports $capture -Output "$fixture/keys"; [IO.File]::ReadAllLines("$fixture/keys") }
    try { Read-Sites; throw 'Missing SARIF was accepted.' } catch [Management.Automation.ItemNotFoundException] {
        if ($_.Exception.Message -notlike "*Example.fixture.sarif*") { throw }
    }
    Write-Report $warnings
    $sites = @(Read-Sites)
    if ($sites.Count -ne 5 -or ($sites -join '') -match 'Api.Limit|StaticField|Policy.First') { throw "Incorrect API scope: $sites" }
    $source[8] = '    public void Run(string input) {}'; Set-Content "$fixture/Api.cs" $source
    $warnings[-1] = New-Warning 9 Run 'Api.Run(string)'; Write-Report $warnings
    if (@(Read-Sites | Where-Object { $_ -cnotin $sites }).Count -ne 1) { throw 'Re-signature not detected.' }
    $props = [xml](Get-Content -Raw "$fixture/Directory.Build.props")
    $policy = $props.SelectSingleNode('/Project/PropertyGroup/DocumentationWarningIds')
    $policy.InnerText = $policy.InnerText.Replace('CS1591;', '')
    $props.Save("$fixture/Directory.Build.props")
    if (@(Read-Sites).Count) { throw 'Removed warning still counted by documentation gate.' }
    Copy-Item "$PSScriptRoot/../../Directory.Build.props" $fixture -Force
    foreach ($rule in 'CS1570','CS1587') {
        Write-Report @((New-Warning 9 Run 'Api.Run(string)' $rule))
        $failed = $false; try { Read-Sites } catch { $failed = $_.Exception.Message.Contains($rule) }
        if (!$failed) { throw "Did not reject $rule." }
    }
    $warning = New-Warning 9 input 'unused' CS1573
    $warning.message.text = "Parameter 'input' has no matching param tag for 'Api.Run(string)'"
    Write-Report @($warning)
    if ((Read-Sites) -notmatch 'CS1573.*Run\(string\).*input') { throw 'Missing parameter not identified.' }
    function Assert-DocFailure([string]$message) {
        try { Read-Sites } catch { if ($_.Exception.Message.Contains($message)) { return }; throw }
        throw "Expected documentation failure: $message"
    }
    Set-Content -LiteralPath $log '{"version":"2.1.0","runs":[{}]}'
    Assert-DocFailure 'Invalid compiler evidence'
    Write-Report @()
    if (@(Read-Sites).Count) { throw 'A warning-free compilation produced documentation keys.' }
    Set-Content $xml '<doc><members/></doc>'
    Assert-DocFailure 'No documentation members or authored warning sites'
    Write-Report @($warnings[0])
    if (@(Read-Sites).Count -ne 1) { throw 'Missing authored warning evidence for undocumented API.' }
    Write-Report @()
    Set-Content $xml '<doc><members><member name="M:Api.Run"><summary> </summary></member></members></doc>'
    Assert-DocFailure 'Missing XML purpose: M:Api.Run'
    Set-Content $xml '<doc><members><member name="M:Api.Run"><summary>Perform the operation.</summary></member></members></doc>'
    Set-Content "$fixture/.gitignore" 'obj/'
    foreach ($generated in 'obj/Generated.cs','capture/android-build/Generated.cs') {
        $warning.locations[0].physicalLocation.artifactLocation.uri = $generated
        Write-Report @($warnings[0], $warning)
        if (@(Read-Sites).Count -ne 1) { throw "Generated warning changed authored keys: $generated" }
    }
    $warning.locations[0].physicalLocation.artifactLocation.uri = 'capture-other/Unknown.cs'
    Write-Report @($warning)
    Assert-DocFailure 'Unmatched CS1573 source'
    & python -I "$PSScriptRoot/test-quality-ratchet.py"
    if ($LASTEXITCODE) { throw 'Baseline comparison self-test failed.' }
    Write-Host 'PASS public API scope, compiler diagnostics, and exact clone/doc comparisons.'
} finally { [IO.Directory]::Delete($fixture,$true) }
