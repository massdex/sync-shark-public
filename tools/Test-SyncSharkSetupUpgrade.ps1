param([Parameter(Mandatory)][string]$Root)
$ErrorActionPreference = 'Stop'
$repository = Split-Path $PSScriptRoot
[void][IO.Directory]::CreateDirectory($Root)
. (Join-Path $PSScriptRoot 'Import-SyncSharkSetupFixture.ps1')
$script:SetupHost='Sync Shark.exe'
$script:SetupCli='syncshark.exe'
$script:SetupUninstall='tools/SyncShark.Uninstall.ps1'
$script:SetupLayout=[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('["Sync Shark.exe","syncshark.exe","content.txt","tools/SyncShark.Uninstall.ps1"]'))
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
function Assert($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Refuses([scriptblock]$Action, [string]$Message) {
    try { & $Action } catch { return }
    throw $Message
}
function Make-Payload([string]$Version) {
    $folder = Join-Path $Root ('payload-' + $Version)
    [IO.Directory]::CreateDirectory($folder) | Out-Null
    $source = Join-Path $Root ($Version + '.cs')
    [IO.File]::WriteAllText($source, @"
using System;
using System.IO;
using System.Reflection;
[assembly:AssemblyFileVersion("$Version.0")]
[assembly:AssemblyInformationalVersion("$Version")]
class Program {
    static int Main(string[] args) {
        string state = Environment.GetEnvironmentVariable("SYNCSHARK_FIXTURE_HOST_STATE");
        switch (String.Join(" ", args)) {
            case "status": return File.Exists(state) && File.ReadAllText(state) != "stopped" ? 0 : 3;
            case "host start": File.WriteAllText(state, "$Version"); return 0;
            case "host stop": File.WriteAllText(state, "stopped"); return 0;
            default: return 2;
        }
    }
}
"@)
    & $compiler /nologo /target:exe "/out:$folder\Sync Shark.exe" $source
    if ($LASTEXITCODE) { throw 'Synthetic payload compilation failed.' }
    Copy-Item -LiteralPath (Join-Path $folder 'Sync Shark.exe') -Destination (Join-Path $folder 'syncshark.exe')
    [IO.File]::WriteAllText((Join-Path $folder 'content.txt'), $Version)
    # The built uninstaller is the predecessor's record of the members it owns.
    $members = @(foreach ($name in 'Sync Shark.exe','syncshark.exe','content.txt') { [ordered]@{Path=$name;Hash=(Get-FileHash -LiteralPath (Join-Path $folder $name) -Algorithm SHA256).Hash} })
    $record = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $members -Compress)))
    [void][IO.Directory]::CreateDirectory((Join-Path $folder 'tools'))
    [IO.File]::WriteAllText((Join-Path $folder $script:SetupUninstall), "`$script:PackageMembers = '$record'")
    $archive = Join-Path $Root ($Version + '.zip')
    Compress-Archive -Path (Join-Path $folder '*') -DestinationPath $archive
    return $archive
}
function Active-Version([string]$Install) {
    return [IO.File]::ReadAllText((Join-Path $Install 'app\content.txt'))
}
$older = Make-Payload '1.2.2'; $old = Make-Payload '1.2.3'; $new = Make-Payload '1.2.4'
$install = Join-Path $Root 'ordinary'
$env:SYNCSHARK_FIXTURE_HOST_STATE = Join-Path $install 'host-state.txt'
Invoke-SetupInstall $old $install
Assert ((Active-Version $install) -ceq '1.2.3') 'First install did not publish the launcher.'
# Recreate the previous release's layout with an actual junction and disposable registration.
[void][IO.Directory]::CreateDirectory((Join-Path $install 'versions/.staging'))
[IO.Directory]::Move((Join-Path $install 'app'),(Join-Path $install 'versions/1.2.3'))
New-Item -ItemType Junction -Path (Join-Path $install 'active') -Target (Join-Path $install 'versions/1.2.3') | Out-Null
[void][IO.Directory]::CreateDirectory((Join-Path $install 'versions/1.0.0'))
$state = Join-Path $install 'host-state.txt'
[IO.File]::WriteAllText($state, '1.2.3')
$registration = Import-Module (Join-Path $PSScriptRoot 'SyncShark.Registration.psm1') -PassThru -Force
$run = [pscustomobject]@{'Sync Shark'=('"' + (Join-Path $install 'active/Sync Shark.exe') + '" --notify-ready')}
Invoke-SetupInstall $new $install -Register {
    param($version,$previous)
    & $registration {
        param($root,$previous,$run)
        function Get-ItemProperty { param($LiteralPath,$ErrorAction) $run }
        function Set-ItemProperty { param($LiteralPath,$Name,$Value) $run.$Name=$Value }
        Update-SyncSharkStartup (Join-Path $root 'active') $previous (Join-Path $root 'app') 'Sync Shark.exe' 'Sync Shark Desktop.exe'
    } $install $previous $run
    Assert ([IO.File]::ReadAllText($state) -ceq 'stopped') 'Host restarted before registration.'
} -Stop {
    param($candidate,$obsolete)
    Assert ([IO.File]::ReadAllText((Join-Path $install 'active/content.txt')) -ceq '1.2.3' -and $obsolete.Count -eq 2) 'Stop must see both predecessors before switching.'
    & (Join-Path $candidate $script:SetupCli) host stop
}
Assert ($run.'Sync Shark' -ceq ('"' + (Join-Path $install 'app/Sync Shark.exe') + '" --notify-ready')) 'Startup no longer points to the installed host.'
Assert ([IO.File]::ReadAllText($state) -ceq '1.2.4') 'Upgrade did not restart the previously running host from the new version.'
Assert (-not (Test-Path (Join-Path $install 'versions')) -and -not (Test-Path (Join-Path $install 'active'))) 'Legacy layout remains after upgrade.'
Assert ((Active-Version $install) -ceq '1.2.4') 'Upgrade did not retarget the launcher.'
Assert (-not ((Get-Item (Join-Path $install 'app')).Attributes -band [IO.FileAttributes]::ReparsePoint)) 'Program directory is not ordinary.'
Refuses { Invoke-SetupInstall $older $install } 'Direct downgrade was accepted.'
Assert ((Active-Version $install) -ceq '1.2.4') 'Downgrade changed the active launcher.'
Assert (-not (Test-Path -LiteralPath (Join-Path $install 'product-root.txt'))) 'Setup created a data pointer.'
Assert (-not (Test-Path -LiteralPath (Join-Path $install 'engine'))) 'Setup created product data.'

$preparation = Join-Path $install ('.staging/' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($preparation) | Out-Null
[IO.File]::WriteAllText((Join-Path $preparation 'partial'), 'incomplete extraction')
$foreignJournal = $preparation + '.journal'
[IO.File]::WriteAllText($foreignJournal, 'keep')
$foreignActive = $preparation + '.active'
New-Item -ItemType Junction -Path $foreignActive -Target $preparation | Out-Null
[IO.File]::WriteAllText($state, 'stopped')
[IO.File]::WriteAllText((Join-Path $install 'app/old-only.txt'), 'user file')
[IO.File]::WriteAllText((Join-Path $install 'app/content.txt'), 'edited')
Invoke-SetupInstall (Make-Payload '1.2.5') $install -Stop {}
$retained = @(Get-ChildItem -LiteralPath (Join-Path $install '.staging') -Filter '*.retired')
Assert ($retained.Count -eq 1 -and [IO.File]::ReadAllText((Join-Path $retained[0].FullName 'old-only.txt')) -ceq 'user file') 'Upgrade lost a file setup never installed.'
$edited = Join-Path $retained[0].FullName 'content.txt'
Assert ((Test-Path -LiteralPath $edited) -and [IO.File]::ReadAllText($edited) -ceq 'edited') 'Upgrade deleted a changed predecessor member.'
Assert (-not (Test-Path -LiteralPath (Join-Path $retained[0].FullName 'Sync Shark.exe')) -and -not (Test-Path -LiteralPath (Join-Path $retained[0].FullName 'syncshark.exe'))) 'Unchanged predecessor members were retained.'
Assert (Test-Path -LiteralPath (Join-Path $retained[0].FullName $script:SetupUninstall)) 'Upgrade deleted the uninstaller of an unproved predecessor.'
Assert ([IO.File]::ReadAllText($state) -ceq 'stopped') 'Upgrade started a previously stopped host.'
Assert ([IO.File]::ReadAllText($foreignJournal) -ceq 'keep') 'Name-only cleanup changed an unproven journal.'
Assert ([SetupFileSystem]::Exists($foreignActive)) 'Name-only cleanup removed an unproven junction.'
Assert ([IO.File]::ReadAllText((Join-Path $preparation 'partial')) -ceq 'incomplete extraction') 'Name-only cleanup changed an unproven preparation.'

# Stop a running predecessor, fail registration after publication, then retry the same package.
[IO.File]::WriteAllText($state,'running')
$retry = Make-Payload '1.2.6'
Refuses { Invoke-SetupInstall $retry $install -Stop { param($candidate) & (Join-Path $candidate $script:SetupCli) host stop } -Register { throw 'interrupted registration' } } 'Registration interruption was ignored.'
Assert ([IO.File]::ReadAllText($state) -ceq 'stopped') 'Fixture did not interrupt a stopped upgrade.'
Invoke-SetupInstall $retry $install
Assert ([IO.File]::ReadAllText($state) -ceq '1.2.6' -and -not (Test-Path (Join-Path $install 'setup.restart'))) 'Retry did not consume the restart intent.'
Assert (@(Get-ChildItem -LiteralPath (Join-Path $install '.staging') -Filter '*.retired').Count -eq 1) 'A fully proven predecessor folder was retained.'

# An edit to the uninstaller outside its list does not stop removal of a fully proven predecessor.
[IO.File]::AppendAllText((Join-Path $install ('app/' + $script:SetupUninstall)), "`n# edited")
[IO.File]::WriteAllText($state,'stopped')
Invoke-SetupInstall (Make-Payload '1.2.7') $install -Stop {}
Assert (@(Get-ChildItem -LiteralPath (Join-Path $install '.staging') -Filter '*.retired').Count -eq 1) 'A fully proven predecessor folder was retained.'

# A member that cannot be deleted stays behind; registration and restart still run.
[IO.File]::SetAttributes((Join-Path $install 'app/content.txt'), [IO.FileAttributes]::ReadOnly)
[IO.File]::WriteAllText($state,'running')
$script:registered = $false
$upgrade = Make-Payload '1.2.8'
try { Invoke-SetupInstall $upgrade $install -Stop { param($candidate) & (Join-Path $candidate $script:SetupCli) host stop } -Register { $script:registered = $true } } catch { Write-Host "Upgrade failed: $_" }
Assert ($script:registered -and [IO.File]::ReadAllText($state) -ceq '1.2.8') 'Cleanup failure stopped registration or restart.'
Assert (@(Get-ChildItem -LiteralPath (Join-Path $install '.staging') -Recurse -Filter content.txt | Where-Object { [IO.File]::ReadAllText($_.FullName) -ceq '1.2.7' }).Count -eq 1) 'An unremovable member was not retained.'
# A listed file that is already gone is not proven removed: the other members go, the uninstaller stays.
$before = @(Get-ChildItem -LiteralPath (Join-Path $install '.staging') -Filter '*.retired' | ForEach-Object Name)
[IO.File]::Delete((Join-Path $install 'app/syncshark.exe'))
[IO.File]::WriteAllText($state,'stopped')
Invoke-SetupInstall (Make-Payload '1.2.9') $install -Stop {}
$added = @(Get-ChildItem -LiteralPath (Join-Path $install '.staging') -Filter '*.retired' | Where-Object { $before -notcontains $_.Name })
Assert ($added.Count -eq 1 -and (Test-Path -LiteralPath (Join-Path $added[0].FullName $script:SetupUninstall))) 'Upgrade deleted the uninstaller despite a missing listed file.'
Assert (-not (Test-Path -LiteralPath (Join-Path $added[0].FullName 'Sync Shark.exe'))) 'A missing listed file stopped removal of proven members.'
Write-Host 'PASS fixed-folder install, legacy upgrade and startup migration, host restart policy, downgrade refusal and untouched data.'
