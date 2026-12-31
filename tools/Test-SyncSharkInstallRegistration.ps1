# Requires Windows with PowerShell 5.1 or later, in a fresh process. Changes no registry key, shortcut or package.
$ErrorActionPreference='Stop'
# The shipped registration reads its errors from the setup catalogue, as setup and uninstall load it.
if (-not ('Massdex.SyncShark.SetupMessages' -as [type])) { Add-Type -Path (Join-Path (Split-Path $PSScriptRoot) 'Installer/SetupMessages.cs') -ReferencedAssemblies ([System.Xml.XmlDocument].Assembly.Location) }
[Massdex.SyncShark.SetupMessages]::Load((Join-Path (Split-Path $PSScriptRoot) 'Installer/setup-strings.xml'))
Import-Module (Join-Path (Split-Path $PSScriptRoot) 'Installer/SyncShark.Registration.psm1') -Force
$contract=Get-Content -Raw -LiteralPath (Join-Path (Split-Path $PSScriptRoot) 'ExplorerMenu/contract.json') | ConvertFrom-Json
$facts=@{contract=$contract;appName='Sync Shark';vendor='Massdex';programFolder='app'} | ConvertTo-Json -Compress
$module=Get-Module SyncShark.Registration
& $module {
    param($facts)
    $script:RegistrationFacts=$facts
    $script:HostProgram='Sync Shark.exe'; $script:CliProgram='syncshark.exe'; $script:HostStart='host start'
    $script:explorerCalls=[Collections.Generic.List[string]]::new()
    function script:Register-ExplorerPackage { $script:explorerCalls.Add('Register') }
    function script:Assert-ExplorerPackage { $script:explorerCalls.Add('Verify') }
    function script:Remove-ExplorerPackage { $script:explorerCalls.Add('Remove'); if ($script:failPackageRemoval) { throw 'fixture package removal failed' } }
    function script:Assert-ExplorerAbsent { $script:explorerCalls.Add('VerifyAbsent') }
    $script:failPackageRemoval=$false
    # In-memory Windows boundaries: run the shipped registration action without touching HKCU or Programs.
    $script:run=[pscustomobject]@{'Sync Shark'='"D:\Product\app\Sync Shark.exe" --notify-ready';'Sync Shark AutoSync'='"D:\Other\Tool.exe"'}
    if (-not (Get-PSDrive -Name D -ErrorAction SilentlyContinue)) { New-PSDrive -Name D -PSProvider FileSystem -Root $env:TEMP | Out-Null }
    $script:emptyRun=$null
    $script:registration=@{}
    $foreign='%SystemRoot%\System32;;"D:\Other;Tools";D:\Product\active-old'
    $script:userPath=$foreign
    $script:pathKind='String'
    $script:environmentKey=[pscustomobject]@{}
    $script:environmentKey | Add-Member ScriptMethod GetValue { param($name,$default,$options)
        if($name -cne 'Path' -or $options -ne 'DoNotExpandEnvironmentNames'){throw 'Expected raw user Path'}
        $script:userPath
    }
    $script:environmentKey | Add-Member ScriptMethod GetValueKind { param($name) $script:pathKind }
    if ('SyncShark.EnvironmentNotice' -as [type]) { throw 'Run the fixture in a fresh PowerShell process.' }
    # Replace only the native boundary so the production wrapper never sends a real broadcast.
    Add-Type -Namespace SyncShark -Name EnvironmentNotice -MemberDefinition @'
public static int Calls;
public static IntPtr SendMessageTimeout(IntPtr window, uint message, UIntPtr wParam, string setting,
    uint flags, uint timeoutMs, out UIntPtr result) {
    if (window.ToInt64() != 0xffff || message != 0x1a || wParam != UIntPtr.Zero ||
        setting != "Environment" || flags != 2 || timeoutMs == 0) throw new ArgumentException("Unexpected environment broadcast");
    Calls++; result = UIntPtr.Zero; return new IntPtr(1);
}
'@
    $script:keyPresent=$false
    $script:subkeys=@()
    $script:stopAfterCreate=$false
    $script:shortcutPresent=$false
    $script:failSave=$false
    $script:stopAfterMarker=$false
    $script:link=[pscustomobject]@{TargetPath='';Arguments='';WorkingDirectory=''}
    $script:link | Add-Member ScriptMethod Save {
        if($script:failSave){throw 'fixture save interruption'}
        $script:shortcutPresent=$true
    }
    $script:shell=[pscustomobject]@{}
    $script:shell | Add-Member ScriptMethod CreateShortcut { param($path) $script:link }
    function script:New-Object { param($ComObject) if($ComObject -cne 'WScript.Shell'){throw 'Unexpected COM boundary'}; $script:shell }
    function script:Assert-SyncSharkOrdinaryTree { param($Path,[switch]$RootOnly,[switch]$AllowMissing) }
    function script:Get-Item { param($LiteralPath,[switch]$Force,$ErrorAction)
        if($LiteralPath -ceq 'HKCU:\Environment'){return $script:environmentKey}
        if($LiteralPath.StartsWith('HKCU:')){[pscustomobject]@{ValueCount=$script:registration.Count;SubKeyCount=$script:subkeys.Count}}
        else {[pscustomobject]@{PSIsContainer=$false;Attributes=[IO.FileAttributes]::Normal}}
    }
    function script:Get-ItemProperty { param($LiteralPath,$ErrorAction) if($LiteralPath.EndsWith("\Run")){return $script:run}; if($script:keyPresent -and $script:registration.Count){[pscustomobject]$script:registration} }
    function script:Remove-ItemProperty { param($LiteralPath,$Name)
        if(-not $LiteralPath.EndsWith('\Run') -or $Name -notin 'Sync Shark','Sync Shark Desktop'){throw 'Unexpected startup removal'}
        $script:run.PSObject.Properties.Remove($Name)
    }
    function script:Rename-ItemProperty { param($LiteralPath,$Name,$NewName)
        if(-not $LiteralPath.EndsWith('\Run') -or $Name -ne 'Sync Shark' -or $NewName -ne 'Sync Shark Desktop'){throw 'Unexpected startup rename'}
        $script:run | Add-Member NoteProperty $NewName $script:run.$Name
        $script:run.PSObject.Properties.Remove($Name)
    }
    function script:Set-ItemProperty { param($LiteralPath,$Name,$Value)
        if(-not $LiteralPath.EndsWith('\Run') -or $Name -ne 'Sync Shark Desktop'){throw 'Unexpected startup change'}
        $script:run.$Name=$Value
    }
    function script:New-Item { param($Path,[switch]$Force) $script:keyPresent=$true; if($script:stopAfterCreate){throw 'fixture termination after create'} }
    function script:New-ItemProperty {
        param($LiteralPath,$Name,$Value,$PropertyType,[switch]$Force)
        if($LiteralPath -ceq 'HKCU:\Environment'){
            if($Name -cne 'Path' -or $PropertyType -notin 'String','ExpandString'){throw 'Expected string user Path'}
            $script:userPath=$Value; $script:pathKind=$PropertyType; return
        }
        $script:registration[$Name]=$Value
        # Simulate termination immediately after the durable ownership write, before any descriptive field.
        if($script:stopAfterMarker -and $Name -ceq 'SyncSharkOwner'){throw 'fixture termination after marker'}
    }
    function script:Test-Path { param($LiteralPath,$PathType) if($LiteralPath -ceq 'HKCU:\Environment'){$true}elseif($LiteralPath.EndsWith('\Run')){$null -ne $script:run -or $script:emptyRun}elseif($LiteralPath.EndsWith('.lnk')){$script:shortcutPresent}elseif($LiteralPath.StartsWith('HKCU:')){$script:keyPresent}else{$true} }
    function script:Remove-Item { param($LiteralPath) if($LiteralPath.EndsWith('.lnk')){$script:shortcutPresent=$false}else{$script:registration=@{};$script:keyPresent=$false} }
    # Reuse an in-memory predecessor shortcut: no Programs directory is created by this fixture.
    $script:shortcutPresent=$true
    $script:link.TargetPath='D:\Product\app\Sync Shark Desktop.exe'
    $script:stopAfterCreate=$true
    try { Invoke-SyncSharkAppRegistration '1.2.3' Register -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'; throw 'Expected creation interruption' }
    catch { if($_.Exception.Message -notlike '*fixture termination after create*'){throw} }
    if(-not $script:keyPresent -or $script:registration.Count){throw 'Expected empty durable key'}
    $script:stopAfterCreate=$false
    $script:subkeys=@('ForeignChild')
    try { Invoke-SyncSharkAppRegistration '1.2.3' Register -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'; throw 'Expected foreign subkey refusal' }
    catch { if($_.Exception.Message -cne [Massdex.SyncShark.SetupMessages]::Text('registration.owned',[object[]]@())){throw} }
    $script:subkeys=@()
    $script:stopAfterMarker=$true
    try { Invoke-SyncSharkAppRegistration '1.2.3' Register -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'; throw 'Expected marker interruption' }
    catch { if($_.Exception.Message -notlike '*fixture termination after marker*'){throw} }
    if($script:registration.Count -ne 1 -or -not $script:registration.ContainsKey('SyncSharkOwner')){throw 'Marker was not the first durable value'}
    $script:stopAfterMarker=$false
    Invoke-SyncSharkAppRegistration '1.2.3' Register -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
    Invoke-SyncSharkAppRegistration '1.2.3' Verify -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
    if($script:run.'Sync Shark' -cne '"D:\Product\app\Sync Shark.exe" --notify-ready' -or $script:run.'Sync Shark AutoSync' -cne '"D:\Other\Tool.exe"'){throw 'Registration changed a host or foreign startup value'}
    $desktop='D:\Product\app\Sync Shark Desktop.exe'
    $trayCommands=('"'+$desktop+'"'),('"'+$desktop+'" --tray')
    foreach ($command in $trayCommands) {
        $script:run=[pscustomobject]@{'Sync Shark'=$command}
        Rename-SyncSharkStartup 'Sync Shark' 'Sync Shark Desktop' $trayCommands
        if($script:run.PSObject.Properties['Sync Shark'] -or $script:run.'Sync Shark Desktop' -cne ('"'+$desktop+'" --tray')){throw 'Desktop startup preference was not migrated to the tray command'}
    }
    $script:run=[pscustomobject]@{'Sync Shark'='"D:\Product\app\syncshark.exe" host start'}
    Rename-SyncSharkStartup 'Sync Shark' 'Sync Shark Desktop' $trayCommands
    if($script:run.'Sync Shark' -cne '"D:\Product\app\syncshark.exe" host start' -or $script:run.PSObject.Properties['Sync Shark Desktop']){throw 'Host startup was not preserved'}
    $script:run=[pscustomobject]@{'Sync Shark'='"'+$desktop+'"';'Sync Shark Desktop'='foreign.exe'}
    Rename-SyncSharkStartup 'Sync Shark' 'Sync Shark Desktop' $trayCommands
    if($script:run.'Sync Shark Desktop' -cne 'foreign.exe' -or -not $script:run.PSObject.Properties['Sync Shark']){throw 'Occupied Desktop startup name was overwritten'}
    # An earlier setup moved the bare command to today's name as it was; each later setup leaves today's command there.
    $script:run=[pscustomobject]@{'Sync Shark Desktop'='"'+$desktop+'"'}
    foreach ($setup in 'first','second') {
        Invoke-SyncSharkAppRegistration '1.2.3' Register -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
        if($script:run.'Sync Shark Desktop' -cne ('"'+$desktop+'" --tray') -or $script:run.PSObject.Properties['Sync Shark']){throw "The $setup setup left the command that opens the window"}
    }
    $script:run=[pscustomobject]@{'Sync Shark AutoSync'='"D:\Other\Tool.exe"'}
    Rename-SyncSharkStartup 'Sync Shark' 'Sync Shark Desktop' $trayCommands
    if($script:run.PSObject.Properties['Sync Shark Desktop']){throw 'A start entry was made where there was none'}
    if($script:link.Arguments -cne '' -or $script:link.TargetPath -ine 'D:\Product\app\Sync Shark Desktop.exe' -or
        $script:registration.UninstallString -notlike '* -ExecutionPolicy Bypass -File *app\tools\SyncShark.Uninstall.ps1*') {throw 'Registration contract differs'}
    if($script:userPath -cne ($foreign+';D:\Product\app') -or $script:pathKind -cne 'String' -or [SyncShark.EnvironmentNotice]::Calls -ne 1){throw 'Fresh user PATH registration differs'}
    $script:link.TargetPath='D:\Product\app\Sync Shark Desktop.exe'
    Invoke-SyncSharkAppRegistration '1.2.4' Register -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
    Invoke-SyncSharkAppRegistration '1.2.4' Verify -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
    if($script:userPath -cne ($foreign+';D:\Product\app') -or [SyncShark.EnvironmentNotice]::Calls -ne 1){throw 'Upgrade left a duplicate or changed foreign entries'}
    $script:failSave=$true
    try { Invoke-SyncSharkAppRegistration '1.2.5' Register -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'; throw 'Expected interruption' }
    catch { if($_.Exception.Message -notlike '*fixture save interruption*'){throw} }
    $script:failSave=$false
    Invoke-SyncSharkAppRegistration '1.2.5' Register -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
    Invoke-SyncSharkAppRegistration '1.2.5' Verify -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
    $script:link.TargetPath='D:\Other\app.exe'
    foreach($operation in @('Register','Remove')) {
        try { Invoke-SyncSharkAppRegistration '1.2.5' $operation -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'; throw 'Expected foreign shortcut refusal' }
        catch { if($_.Exception.Message -cne [Massdex.SyncShark.SetupMessages]::Text('shortcut.owned',[object[]]@())){throw} }
    }
    $script:link.TargetPath='D:\Product\app\Sync Shark Desktop.exe'
    $owner=$script:registration.SyncSharkOwner
    $script:registration.Remove('SyncSharkOwner')
    foreach($operation in @('Register','Remove')) {
        try { Invoke-SyncSharkAppRegistration '1.2.5' $operation -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'; throw 'Expected foreign registry refusal' }
        catch { if($_.Exception.Message -cne [Massdex.SyncShark.SetupMessages]::Text('registration.owned',[object[]]@())){throw} }
    }
    $script:registration.SyncSharkOwner=$owner
    $script:userPath += ';"d:/PRODUCT/app/"'
    $script:run=[pscustomobject]@{'Sync Shark Desktop'='"D:\Product\app\Sync Shark Desktop.exe" --tray';'Sync Shark AutoSync'='"D:\Other\Tool.exe"'}
    $script:failPackageRemoval=$true
    try { Invoke-SyncSharkAppRegistration '1.2.5' Remove -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'; throw 'Expected package failure' }
    catch { if ($_.Exception.Message -cne 'fixture package removal failed') { throw } }
    if ($script:explorerCalls[-1] -cne 'Remove' -or -not $script:registration['UninstallString']) { throw 'Package failure removed the uninstall retry entry.' }
    $script:failPackageRemoval=$false
    Invoke-SyncSharkAppRegistration '1.2.5' Remove -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
    Invoke-SyncSharkAppRegistration '1.2.5' VerifyAbsent -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
    if($script:run.PSObject.Properties['Sync Shark Desktop'] -or $script:run.'Sync Shark AutoSync' -cne '"D:\Other\Tool.exe"'){throw 'Uninstall kept Desktop startup or changed a foreign startup entry'}
    $script:run | Add-Member NoteProperty 'Sync Shark Desktop' 'foreign.exe'
    $script:keyPresent=$true
    Invoke-SyncSharkAppRegistration '1.2.5' Remove -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
    Invoke-SyncSharkAppRegistration '1.2.5' VerifyAbsent -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
    Invoke-SyncSharkAppRegistration '1.2.5' Remove -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
    if($script:run.'Sync Shark Desktop' -cne 'foreign.exe'){throw 'Uninstall removed a foreign Desktop startup value'}
    # The entry that starts sync goes with the program in each form this installation can have written, and so does the tray's
    # beside it. Until then the uninstall is not complete. Another program or installation keeps its command.
    $tray='"D:\Product\app\Sync Shark Desktop.exe" --tray'
    foreach($command in '"D:\Product\app\Sync Shark.exe"','"D:\Product\app\Sync Shark.exe" --notify-ready','"D:\Product\app\syncshark.exe" host start'){
        $script:run=[pscustomobject]@{'Sync Shark'=$command;'Sync Shark Desktop'='foreign.exe'}
        $remains=$false
        try { Invoke-SyncSharkAppRegistration '1.2.5' VerifyAbsent -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1' }
        catch { if($_.Exception.Message -cne [Massdex.SyncShark.SetupMessages]::Text('registration.remains',[object[]]@())){throw}; $remains=$true }
        if(-not $remains){throw "Uninstall did not notice the remaining sync startup: $command"}
        $script:run.'Sync Shark Desktop'=$tray
        Invoke-SyncSharkAppRegistration '1.2.5' Remove -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
        if(@($script:run.PSObject.Properties).Count){throw "Uninstall kept a startup entry beside: $command"}
        Invoke-SyncSharkAppRegistration '1.2.5' VerifyAbsent -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
    }
    foreach($command in 'foreign.exe','"D:\Other\app\Sync Shark.exe"','"D:\Product\app\Sync Shark.exe" --other'){
        $script:run=[pscustomobject]@{'Sync Shark'=$command;'Sync Shark Desktop'=$tray}
        Invoke-SyncSharkAppRegistration '1.2.5' Remove -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
        Invoke-SyncSharkAppRegistration '1.2.5' VerifyAbsent -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
        if($script:run.'Sync Shark' -cne $command -or $script:run.PSObject.Properties['Sync Shark Desktop']){throw "Uninstall removed a foreign sync startup or kept its own tray startup: $command"}
    }
    # The Run key is optional: an absent key and an empty key both mean no startup value.
    foreach($absent in @($null,'empty')){
        $script:run=$null; $script:emptyRun=$absent
        Invoke-SyncSharkAppRegistration '1.2.5' Remove -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
        Invoke-SyncSharkAppRegistration '1.2.5' VerifyAbsent -DesktopExecutable 'Sync Shark Desktop.exe' -ProductRoot 'D:\Product' -UninstallEntry 'tools/SyncShark.Uninstall.ps1'
    }
    $script:emptyRun=$null
    if($script:userPath -cne ($foreign+';"d:/PRODUCT/app/"') -or $script:pathKind -cne 'String' -or [SyncShark.EnvironmentNotice]::Calls -ne 2){throw 'Uninstall or replay changed foreign user PATH entries'}
    $argsForApp=@{DesktopExecutable='Sync Shark Desktop.exe';ProductRoot='D:\Product';UninstallEntry='tools/SyncShark.Uninstall.ps1'}
    foreach ($kind in 'ExpandString','String',$null) {
        $script:pathKind=$kind
        $before=if($kind){$foreign+';"%SystemDrive%/PRODUCT/app/"'}else{$null}
        $script:userPath=$before
        # Use the fixture drive's real spelling without changing any process environment variable.
        $root=Join-Path $env:SystemDrive 'Product'
        $argsForApp.ProductRoot=$root
        $script:shortcutPresent=$true
        $script:link.TargetPath=Join-Path $root 'app/Sync Shark Desktop.exe'
        $count=[SyncShark.EnvironmentNotice]::Calls
        foreach ($version in '1.2.3','1.2.4') {
            Invoke-SyncSharkAppRegistration $version Register @argsForApp
            Invoke-SyncSharkAppRegistration $version Verify @argsForApp
        }
        $added=$kind -ne 'ExpandString'
        $active=Join-Path $root 'app'
        $expected=if(!$added){$before}elseif($before){$before+';'+$active}else{$active}
        $expectedKind=if($kind){$kind}else{'ExpandString'}
        if($script:userPath -cne $expected -or $script:pathKind -cne $expectedKind){throw "Incorrect install/upgrade PATH or type: $kind"}
        Invoke-SyncSharkAppRegistration '1.2.4' Remove @argsForApp
        Invoke-SyncSharkAppRegistration '1.2.4' VerifyAbsent @argsForApp
        if($script:userPath -cne [string]$before -or $script:pathKind -cne $expectedKind -or [SyncShark.EnvironmentNotice]::Calls -ne ($count+2*[int]$added)){throw "Incorrect uninstall bytes, type or notifications: $kind"}
    }
    $script:userPath=$foreign+';'+$active
    Update-SyncSharkUserPath $active Remove
    if ($script:userPath -cne $foreign) { throw 'Uninstall left a pre-existing exact active entry.' }
    # The approval from Settings registers the Explorer menu and nothing else: a removed Start menu link, PATH entry or startup
    # value stays removed, and another application's link does not stop the menu.
    function script:Get-SyncSharkUntrustedCertificates { if ($script:untrusted) { 'certificate' } }
    function script:Request-SetupApproval { $script:untrusted=$false }
    function script:Get-SetupMissingApproval { }
    $desktop=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) '@PRODUCT@/app/Sync Shark Desktop.exe'
    $script:run=[pscustomobject]@{'Sync Shark'='"'+[IO.Path]::GetFullPath($desktop)+'"'}
    $script:link.TargetPath='D:\Other\app.exe'
    $settings={ ConvertTo-Json -Compress @($script:shortcutPresent,$script:link.TargetPath,$script:userPath,$script:run,$script:keyPresent,$script:registration,[SyncShark.EnvironmentNotice]::Calls) }
    foreach ($linkPresent in $false,$true) {
        $script:untrusted=$true; $script:shortcutPresent=$linkPresent; $script:explorerCalls.Clear()
        $before=& $settings
        $missing=Invoke-SyncSharkApproval -Request
        if ($missing -or ($script:explorerCalls -join ',') -cne 'Register') { throw 'The approval from Settings did not register the Explorer menu.' }
        if ((& $settings) -cne $before) { throw 'The approval from Settings changed another registration.' }
    }
    'PASS user PATH install, upgrade, removal, replay; both startup entries; per-user ARP fields, process-scoped policy, empty-key and marker-first replay, partial uninstall, interrupted save, foreign ownership and the approval from Settings'
} $facts
Remove-Module SyncShark.Registration
