# Requires: Windows, PowerShell 7 (pwsh on PATH), git, Python 3.10+; dot-sourced by Test-PreReview.ps1.
# Fixtures of the registry reader and of prereview_checks.py: receipts, grown units and registration.
function Test-RegistryFixtures {
    # A registry entry inside a comment is not registered; a string that looks like a comment hides nothing.
    $index = Get-CheckRegistryIndex -Text @'
[
    new(nameof(FooChecks), FooChecks.Run), /* new(nameof(BarChecks), BarChecks.Run), */
    // new(nameof(QuuxChecks), QuuxChecks.Run),
    new(nameof(UrlChecks), () => UrlChecks.Run("http://h/p")), new(nameof(BazChecks), BazChecks.Run),
    new(nameof(GlobChecks), () => GlobChecks.Run("src/*.cs")), new(nameof(LastChecks), LastChecks.Run),
]
'@
    Assert-True (-not $index.Methods.ContainsKey('BarChecks.Run')) 'registry: a /* */ commented entry is not registered'
    Assert-True (-not $index.Methods.ContainsKey('QuuxChecks.Run')) 'registry: a // commented entry is not registered'
    foreach ($name in 'FooChecks', 'BazChecks', 'LastChecks') { Assert-True ($index.Methods.ContainsKey("$name.Run")) "registry: $name beside a comment or string is registered" }
    $named = Get-CheckRegistryIndex -Text 'new(nameof(Act.FooChecks.Pin), Act.FooChecks.Pin), new(nameof(Act.FooChecks.Missing), Act.FooChecks.Other)'
    Assert-True (($named.Methods['Act.FooChecks.Pin'] -join ',') -ceq 'Pin' -and !$named.Methods.ContainsKey('Act.FooChecks.Missing') -and !$named.Methods.ContainsKey('Act.FooChecks.Other')) 'registry: a method-named entry identifies its exact callable'

    # An explicit -Controls runs the witness check even with no test change.
    Assert-True (-not (Test-ShouldRunTests -TestChanged $false -ControlsPath '')) 'gate: tests skipped when no test changed and no controls'
    Assert-True (Test-ShouldRunTests -TestChanged $false -ControlsPath 'controls.json') 'gate: -Controls runs tests on a src-only lane'
    Assert-True (Test-ShouldRunTests -TestChanged $true -ControlsPath '') 'gate: tests run when a test file changed'
}

function Test-ReceiptFixtures {
    param([string]$temp, [string]$checkScript, [string]$ratchetScript)
    # Check 1: structure-debt receipt freshness, via the Python helper.
    $r1 = Join-Path $temp 'receipt'
    New-FixtureRepo -Path $r1
    New-Item -ItemType Directory -Path (Join-Path $r1 'core') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $r1 'tools/ci') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $r1 'core/Rep.cs') -Value @('namespace N;', '', 'public class Rep { }') -NoNewline:$false
    $r1base = Commit-Fixture -Path $r1 -Message 'base'
    Set-Content -LiteralPath (Join-Path $r1 'core/Rep.cs') -Value @('namespace N;', '', 'public class Rep { public int Value; }') -NoNewline:$false
    $debtPlaceholder = @('# Structure debt register', '', '## core/Rep.cs', '', '<!-- spec-source: 000000000000~000000000000~000000000000~000000000000~000000000000~0000 -->', '', 'pending')
    Set-Content -LiteralPath (Join-Path $r1 'tools/ci/structure-debt.md') -Value $debtPlaceholder -NoNewline:$false
    $r1head = Commit-Fixture -Path $r1 -Message 'head'
    $refresh = Invoke-Python -Root $r1 -Arguments @($ratchetScript, '--root', $r1, '--refresh-register', 'core/Rep.cs')
    Assert-True ($refresh.ExitCode -eq 0) 'receipt fixture: refresh-register succeeds'
    $receiptArgs = @($checkScript, '--check', 'receipt', '--repo', $r1, '--base', $r1base, '--head', $r1head)
    Assert-True ((Invoke-Python -Root $r1 -Arguments $receiptArgs).ExitCode -eq 0) 'receipt: a fresh receipt passes'
    Set-Content -LiteralPath (Join-Path $r1 'tools/ci/structure-debt.md') -Value $debtPlaceholder -NoNewline:$false
    $receiptStale = Invoke-Python -Root $r1 -Arguments $receiptArgs
    Assert-True ($receiptStale.ExitCode -eq 1) 'receipt: a stale receipt fails'
    Assert-True ($receiptStale.Output -like '*--refresh-register*') 'receipt: the failure prints the refresh command'
}

function Test-GrowthFixtures {
    param([string]$temp, [string]$checkScript)
    # Check 2: a grown unit needs its own verdict; a register receipt does not settle it.
    function New-GrowSource {
        param([int]$Interior, [string]$Comment)
        $lines = @('namespace N;', '', 'public class Grow', '{', "    // $Comment", '    public static void Big()', '    {')
        for ($i = 0; $i -lt $Interior; $i++) { $lines += "        var value$i = $i;" }
        $lines += @('    }', '}')
        $lines
    }
    $r2 = Join-Path $temp 'grown'
    New-FixtureRepo -Path $r2
    New-Item -ItemType Directory -Path (Join-Path $r2 'core') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $r2 'core/Grow.cs') -Value (New-GrowSource -Interior 42 -Comment 'old') -NoNewline:$false
    $r2base = Commit-Fixture -Path $r2 -Message 'base'
    Set-Content -LiteralPath (Join-Path $r2 'core/Grow.cs') -Value (New-GrowSource -Interior 48 -Comment 'old') -NoNewline:$false
    $r2head = Commit-Fixture -Path $r2 -Message 'head'
    $grownArgs = @($checkScript, '--check', 'grown', '--repo', $r2, '--base', $r2base, '--head', $r2head)
    Assert-True ((Invoke-Python -Root $r2 -Arguments $grownArgs).ExitCode -eq 1) 'grown: a longer unit without a verdict fails'
    # PASS: a changed file whose debt units did not grow.
    $r2b = Join-Path $temp 'grown-flat'
    New-FixtureRepo -Path $r2b
    New-Item -ItemType Directory -Path (Join-Path $r2b 'core') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $r2b 'core/Grow.cs') -Value (New-GrowSource -Interior 48 -Comment 'old') -NoNewline:$false
    $flatBase = Commit-Fixture -Path $r2b -Message 'base'
    Set-Content -LiteralPath (Join-Path $r2b 'core/Grow.cs') -Value (New-GrowSource -Interior 48 -Comment 'new') -NoNewline:$false
    $flatHead = Commit-Fixture -Path $r2b -Message 'head'
    Assert-True ((Invoke-Python -Root $r2b -Arguments @($checkScript, '--check', 'grown', '--repo', $r2b, '--base', $flatBase, '--head', $flatHead)).ExitCode -eq 0) 'grown: a same-size change passes'
}

# One function over 40 lines on purpose: its cases vary the registry of one small repository.
function Test-RegistrationFixtures {
    param([string]$temp, [string]$checkScript)
    # Check 5: registration, exemptions and control witness, via the Python helper.
    $r5 = Join-Path $temp 'registration'
    New-FixtureRepo -Path $r5
    New-Item -ItemType Directory -Path (Join-Path $r5 'core/SyncShark.Core.Tests') -Force | Out-Null
    Invoke-Git -Root $r5 -ArgumentList @('commit', '--allow-empty', '-m', 'base', '--no-gpg-sign') | Out-Null
    $r5base = (Invoke-Git -Root $r5 -ArgumentList @('rev-parse', 'HEAD')).Trim()
    New-Item -ItemType Directory -Force -Path (Join-Path $r5 'core/SyncShark.Core.Tests/Run') | Out-Null
    Set-Content -LiteralPath (Join-Path $r5 'core/SyncShark.Core.Tests/FooChecks.cs') -Value @('namespace Massdex.SyncShark.Engine.Tests;', 'public static class FooChecks { public static async Task Run() { await Task.CompletedTask; } }') -NoNewline:$false
    Set-Content -LiteralPath (Join-Path $r5 'core/SyncShark.Core.Tests/Run/NewThingChecks.cs') -Value @('namespace Massdex.SyncShark.Engine.Tests.Run;', 'public static class NewThingChecks { public static void Run() { var m = typeof(Massdex.SyncShark.Engine.Run.Monitor); } }') -NoNewline:$false
    Set-Content -LiteralPath (Join-Path $r5 'core/SyncShark.Core.Tests/InlineChecks.cs') -Value @('namespace Massdex.SyncShark.Engine.Tests;', 'public static class InlineChecks { public static void Run() { Other.Run(); } }') -NoNewline:$false
    Set-Content -LiteralPath (Join-Path $r5 'core/SyncShark.Core.Tests/CheckRegistry.cs') -Value 'namespace T; public static class CheckRegistry { }' -NoNewline:$false
    $r5head = Commit-Fixture -Path $r5 -Message 'head'
    $entries = 'new(nameof(FooChecks), FooChecks.Run), new(nameof(InlineChecks), InlineChecks.Run), new(nameof(Run.NewThingChecks), Run.NewThingChecks.Run)'
    $regAll = New-RegistryJson -RegistryText $entries -Path (Join-Path $temp 'registry-all.json')
    $testsBase = @($checkScript, '--check', 'tests', '--repo', $r5, '--base', $r5base, '--head', $r5head)
    Assert-True ((Invoke-Python -Root $r5 -Arguments ($testsBase + @('--registry', $regAll))).ExitCode -eq 0) 'tests: every check registered under its namespace passes'
    # Each entry in turn is removed; InlineChecks also proves that an in-file x.Run() call does not register it.
    foreach ($missing in 'FooChecks', 'Run.NewThingChecks', 'InlineChecks') {
        $without = ($entries -split ', (?=new\()' | Where-Object { $_ -notlike "new(nameof($missing)*" }) -join ', '
        $json = New-RegistryJson -RegistryText $without -Path (Join-Path $temp "registry-no-$missing.json")
        $run = Invoke-Python -Root $r5 -Arguments ($testsBase + @('--registry', $json))
        Assert-True ($run.ExitCode -eq 1 -and $run.Output -like "*$($missing.Split('.')[-1]).Run*") "tests: the removed entry $missing fails"
    }

    # A direct call from a registered entry point registers its callee; a call from any other method does not.
    $callRoot = Join-Path $temp 'call-registration'
    New-Item -ItemType Directory -Force -Path (Join-Path $callRoot 'core/SyncShark.Core.Tests/Run') | Out-Null
    $callerPath = Join-Path $callRoot 'core/SyncShark.Core.Tests/Run/CallerChecks.cs'
    $callerText = 'namespace T.Run; public static class CallerChecks { public static void Run() { StorageCostChecks.Run(); } }'
    Set-Content -LiteralPath $callerPath -Value $callerText
    Set-Content -LiteralPath (Join-Path $callRoot 'core/SyncShark.Core.Tests/Run/StorageCostChecks.cs') -Value 'namespace T.Run; public static class StorageCostChecks { public static void Run() { } }'
    $callJson = New-RegistryJson -RegistryText 'new(nameof(Run.CallerChecks), Run.CallerChecks.Run)' -Path (Join-Path $temp 'call-registry.json')
    $callArgs = @($checkScript, '--check', 'tests', '--repo', $callRoot, '--registry', $callJson)
    $callRun = Invoke-Python -Root $callRoot -Arguments $callArgs
    Assert-True ($callRun.ExitCode -eq 0) ('calls: a registered entry point and its direct callee pass: ' + $callRun.Output)
    Set-Content -LiteralPath $callerPath -Value ($callerText.Replace('StorageCostChecks.Run();', '') -replace '\}\s*$', 'private static void Unregistered() { StorageCostChecks.Run(); } }')
    $unregisteredCaller = Invoke-Python -Root $callRoot -Arguments $callArgs
    Assert-True ($unregisteredCaller.ExitCode -eq 1 -and $unregisteredCaller.Output -like '*StorageCostChecks.Run*') 'calls: a call only from an unregistered method still fails'

    # Control witness: in its group, in another group, and not registered.
    foreach ($case in @(@{ Witness = 'FooChecks.Run'; Group = 'FooChecks'; Code = 0 }, @{ Witness = 'FooChecks.Run'; Group = 'InlineChecks'; Code = 1 },
        @{ Witness = 'Missing.Thing'; Group = 'FooChecks'; Code = 1 })) {
        $controls = Join-Path $temp 'controls.json'
        @{ control1 = @{ witness = $case.Witness; groups = @($case.Group) } } | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $controls
        $run = Invoke-Python -Root $r5 -Arguments ($testsBase + @('--registry', $regAll, '--controls', $controls))
        Assert-True ($run.ExitCode -eq $case.Code) "tests: witness $($case.Witness) submitted to $($case.Group) exits $($case.Code)"
    }
}
