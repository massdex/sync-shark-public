# Requires Windows PowerShell 5.1, the packaged registration module and setup resources.
# Per-user house setup: the package builder fills in its own version and file hashes.
# Nothing read from the installation is treated as a record of what setup owns.
# The next version's setup reads PackageMembers below from this built file to remove only these members.
$ErrorActionPreference = 'Stop'
$script:PackageMembers = '@PUBLISHED_MEMBERS@'
$script:PackageVersion = '@PUBLISHED_VERSION@'
$script:UninstallSource = $MyInvocation.MyCommand.ScriptBlock.Ast.Extent.Text

# Return the same no-follow handle used for the hash; read-only sharing permits launching the CLI.
function Open-PackageMember([string]$Path, [string]$Hash) {
    $file = [SetupFileSystem]::OpenFile($Path)
    try {
        if ($file.Hash() -cne $Hash) { throw ([Massdex.SyncShark.SetupMessages]::Text('uninstall.changed',[object[]]@($Path))) }
        return $file
    } catch { $file.Dispose(); throw }
}

function Stop-PackageDesktop($Desktop) {
    $name = [IO.Path]::GetFileName($Desktop.Path)
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    foreach ($row in Get-CimInstance Win32_Process -Filter "Name='$name'") {
        if ((Invoke-CimMethod -InputObject $row -MethodName GetOwnerSid).Sid -ne $sid) { continue }
        $process = Get-Process -Id $row.ProcessId -ErrorAction SilentlyContinue
        if (-not $process) { continue }
        try {
            if ($Desktop.IsProcessImage($process.SafeHandle)) { $process.Kill(); $process.WaitForExit() }
        } catch { if (-not $process.HasExited) { throw } }
        finally { $process.Dispose() }
    }
}

function Show-UninstallChoice($dark) {
    Add-Type -AssemblyName PresentationFramework
    $ink,$paper,$warning,$band,$edge,$accent = if ($dark) { '#f6f6f6','#272727','#ff9a9a','#202020','#444','#72c4fa' } else { '#202020','White','#ac2432','#f4f4f4','#dadde0','#0768b1' }
    # Device-independent units keep the checkbox, text and spacing on the same scale.
    $form = [Windows.Markup.XamlReader]::Parse(@"
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" SizeToContent="WidthAndHeight" ResizeMode="NoResize" WindowStartupLocation="CenterScreen" Foreground="$ink" Background="$paper" FontFamily="Segoe UI" FontSize="15" UseLayoutRounding="True">
  <StackPanel Width="548" Background="$paper">
    <StackPanel Margin="24,16,24,20">
      <TextBlock Name="question" FontWeight="SemiBold" FontSize="21" TextWrapping="Wrap"/>
      <TextBlock Name="stop" Margin="0,7,0,15" TextWrapping="Wrap"/>
      <CheckBox Name="data" Foreground="$ink" FontWeight="SemiBold" VerticalContentAlignment="Center" Padding="10,0,0,0">
        <CheckBox.Template>
          <ControlTemplate TargetType="CheckBox">
            <StackPanel Orientation="Horizontal" Background="Transparent">
              <Border Name="mark" Width="18" Height="18" BorderThickness="1" BorderBrush="$ink" CornerRadius="2" Background="$band">
                <Path Name="tick" Data="M3,8 L7,12 14,4" Stroke="$paper" StrokeThickness="2" Visibility="Hidden"/>
              </Border>
              <ContentPresenter Margin="{TemplateBinding Padding}" VerticalAlignment="Center"/>
            </StackPanel>
            <ControlTemplate.Triggers>
              <Trigger Property="IsChecked" Value="True">
                <Setter TargetName="mark" Property="Background" Value="$accent"/>
                <Setter TargetName="mark" Property="BorderBrush" Value="$accent"/>
                <Setter TargetName="tick" Property="Visibility" Value="Visible"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </CheckBox.Template>
      </CheckBox>
      <TextBlock Margin="28,5,0,0" FontSize="14" TextWrapping="Wrap"><Run Name="explain"/><Run Name="permanent" Foreground="$warning" FontWeight="SemiBold"/><Run Name="files"/></TextBlock>
      <TextBlock Name="offline" Margin="28,5,0,0" FontSize="13" TextWrapping="Wrap"/>
    </StackPanel>
    <Border BorderThickness="0,1,0,0" BorderBrush="$edge" Background="$band" Padding="20,12">
      <StackPanel Orientation="Horizontal" HorizontalAlignment="Right" TextElement.FontSize="13">
        <StackPanel.Resources>
          <ControlTemplate x:Key="plain" TargetType="Button">
            <Border Name="rim" MinWidth="95" Height="32" Padding="16,0" Background="$band" BorderBrush="$edge" BorderThickness="1" CornerRadius="5">
              <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsKeyboardFocused" Value="True">
                <Setter TargetName="rim" Property="BorderBrush" Value="#3588bd"/>
                <Setter TargetName="rim" Property="BorderThickness" Value="2"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </StackPanel.Resources>
        <Button Name="Remove" Template="{StaticResource plain}" Foreground="$warning"/>
        <Button Name="Cancel" Template="{StaticResource plain}" Foreground="$ink" Margin="10,0,0,0" IsCancel="True"/>
      </StackPanel>
    </Border>
  </StackPanel>
</Window>
"@)
    $form.Title = '@TITLE@'
    foreach ($key in 'question','stop','explain','permanent','files','offline') { $form.FindName($key).Text = [Massdex.SyncShark.SetupMessages]::Text("uninstall.$key") }
    foreach ($key in 'data','Remove','Cancel') { $form.FindName($key).Content = [Massdex.SyncShark.SetupMessages]::Text("uninstall.$key") }
    $form.FindName('Remove').Add_Click({ $form.DialogResult = $true })
    if ($dark) { $form.Add_SourceInitialized({ [void][SetupFileSystem]::DwmSetWindowAttribute([Windows.Interop.WindowInteropHelper]::new($form).Handle,20,[ref]1,4) }) }
    $form.Add_ContentRendered({ [void]$form.FindName('Cancel').Focus() })
    if ($form.ShowDialog()) { return $form.FindName('data').IsChecked }
}

function Invoke-PackageCommand($launcher,$step) {
    try {
        $reply = & $launcher @args 2>$null
        if ($LASTEXITCODE -ne 0) { throw [IO.IOException]::new() }
        if ($step -in 'accounts','drives') {
            if ($reply -isnot [string] -or !$reply.StartsWith('[')) { throw [IO.InvalidDataException]::new() }
            foreach ($row in (ConvertFrom-Json -InputObject $reply)) {
                $id = if ($step -eq 'accounts') { $row.id } else { $row.account }
                if ([string]::IsNullOrWhiteSpace($id)) { throw [IO.InvalidDataException]::new() }
                $row
            }
        }
    } catch { throw ([Massdex.SyncShark.SetupMessages]::Text($step)) }
}

function Read-PackagePairs {
    $folder = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
    $file = Join-Path $folder 'settings.json'
    $parents = [SetupFileSystem]::OpenAncestry([IO.Path]::GetDirectoryName($folder),$false)
    try {
        if ($parents.Identity -contains $product.Identity -or [SetupFileSystem]::Exists($folder)) { throw [IO.InvalidDataException]::new() }
        [void][IO.Directory]::CreateDirectory($folder)
        $private = [SetupFileSystem]::OpenDirectory($folder)
        try {
            Invoke-PackageCommand $launcher settings settings save --path $file
            $settings = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($file))
        } finally {
            try { [IO.File]::Delete($file) } finally { $private.Dispose() }
            [IO.Directory]::Delete($folder)
        }
    } finally { foreach ($entry in $parents) { $entry.Dispose() } }
    if ($settings.pairs -isnot [pscustomobject]) { throw [IO.InvalidDataException]::new() }
    foreach ($pair in $settings.pairs.PSObject.Properties) {
        $path = $pair.Value.localRoot
        if ($path -isnot [string] -or $path -notmatch '^[A-Za-z]:[\\/]' -or !$pair.Name) { throw [IO.InvalidDataException]::new() }
        # PairRoots.BoundIfAvailable skips a missing root, so pairs remove can still forget it.
        try { $chain = [SetupFileSystem]::OpenAncestry($path,$false,$true) }
        catch [IO.DirectoryNotFoundException] {
            $pair.Name
            continue
        }
        try {
            if ($chain.Identity -contains $product.Identity -or $held.Identity -contains $chain[-1].Identity) { throw [IO.InvalidDataException]::new() }
        } finally { foreach ($entry in $chain) { $entry.Dispose() } }
        $pair.Name
    }
}

function Assert-SentImages($path) {
    $dir = [SetupFileSystem]::OpenDirectory($path)
    try {
        foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($path)) {
            if (!([IO.File]::GetAttributes($entry) -band [IO.FileAttributes]::Directory)) { throw ([Massdex.SyncShark.SetupMessages]::Text('unsent')) }
            Assert-SentImages $entry
        }
    } finally { $dir.Dispose() }
}

function Remove-PackageAccounts {
    try { $pairs = @(Read-PackagePairs) }
    catch { throw ([Massdex.SyncShark.SetupMessages]::Text('settings')) }
    $accounts = @(Invoke-PackageCommand $launcher accounts accounts list)
    $drives = Invoke-PackageCommand $launcher drives drives list
    $script:removalMessage = 'uninstall.stopped'
    foreach ($drive in $drives) {
        if ($drive.preference -or $drive.mounted) { Invoke-PackageCommand $launcher disable drives disable --account $drive.account --confirm }
    }
    $images = Join-Path $Root 'Drive images'
    if ([SetupFileSystem]::Exists($images)) { Assert-SentImages $images }
    foreach ($id in $pairs) { Invoke-PackageCommand $launcher pair pairs remove --pair $id --choice now }
    Invoke-PackageCommand $launcher bin bin empty --confirm
    foreach ($account in $accounts) { Invoke-PackageCommand $launcher disconnect accounts disconnect --account $account.id }
}

# Prove the whole folder before deleting anything: a link keeps all of it.
function Remove-PackageData($product) {
    foreach ($name in '@ENGINE@','state','logs','backups','updates') {
        $items = [Collections.Generic.List[SetupFileSystem]]::new()
        try {
            $path = Join-Path $product.Path $name
            if (![SetupFileSystem]::Exists($path)) { continue }
            $items.Add([SetupFileSystem]::OpenMutableDirectory($path))
            if ($items[0].GetFinalPath() -cne ($product.GetFinalPath() + '\' + $name)) { throw [IO.InvalidDataException]::new() }
            $pending = [Collections.Generic.Queue[SetupFileSystem]]::new($items)
            while ($pending.Count) {
                $parent = $pending.Dequeue()
                $parent.Verify()
                foreach ($child in [IO.Directory]::GetFileSystemEntries($parent.Path)) {
                    $directory = [IO.File]::GetAttributes($child) -band [IO.FileAttributes]::Directory
                    $item = if ($directory) { [SetupFileSystem]::OpenMutableDirectory($child) } else { [SetupFileSystem]::OpenMutableFile($child) }
                    $items.Add($item)
                    if ($directory) { $pending.Enqueue($item) }
                    if ($item.GetFinalPath() -cne ($parent.GetFinalPath() + '\' + [IO.Path]::GetFileName($child))) { throw [IO.InvalidDataException]::new() }
                }
            }
            for ($n=$items.Count-1; $n -ge 0; $n--) { $items[$n].Delete() }
        } catch { $retained = $true }
        finally { foreach ($item in $items) { $item.Dispose() } }
    }
    if ($retained) { Write-Warning ([Massdex.SyncShark.SetupMessages]::Text('uninstall.retained')) }
}

# Verify every runtime file and hold it against change while the app and then the host are stopped.
function Stop-PackageRuntime([string]$target, $members, [scriptblock]$Stop) {
    $launch = [Collections.Generic.List[IDisposable]]::new()
    try {
        $launch.Add([SetupFileSystem]::OpenDirectory($target))
        $hostPresent = [SetupFileSystem]::Exists((Join-Path $target '@HOST@'))
        $desktop = $null; $launcher = $null
        foreach ($member in $members) {
            if ([IO.Path]::GetFileName($member.Path) -cne $member.Path) { continue }
            $path = Join-Path $target $member.Path
            if (-not $hostPresent -and ($member.Path -cne '@DESKTOP@' -or -not [SetupFileSystem]::Exists($path))) { continue }
            $verified = Open-PackageMember $path $member.Hash
            $launch.Add($verified)
            if ($member.Path -ceq '@CLI@') { $launcher = $verified.Path }
            if ($member.Path -ceq '@DESKTOP@') { $desktop = $verified }
        }
        if ($RemoveData) {
            if (!$launcher) { throw ([Massdex.SyncShark.SetupMessages]::Text('settings')) }
            Remove-PackageAccounts
        }
        if ($desktop) { Stop-PackageDesktop $desktop }
        if ($hostPresent) {
            if (-not $launcher) { throw ([Massdex.SyncShark.SetupMessages]::Text('payload.missing',[object[]]@('@CLI@'))) }
            & $Stop $launcher
        }
    } finally { foreach ($handle in $launch) { $handle.Dispose() } }
}

function Remove-SyncSharkPackage([string]$Root, [scriptblock]$Unregister, [scriptblock]$Stop, [switch]$RemoveData) {
    $version = $script:PackageVersion
    if ($version -cnotmatch '^\d+\.\d+\.\d+$') { throw ([Massdex.SyncShark.SetupMessages]::Text('uninstall.unbuilt',[object[]]@())) }
    $members = ConvertFrom-Json ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($script:PackageMembers)))
    $target = [IO.Path]::GetFullPath((Join-Path $Root '@PROGRAM@'))
    $held = [Collections.Generic.List[IDisposable]]::new()
    try {
        # Pin ordinary ancestors and share the setup claim through the last filesystem effect.
        foreach ($handle in [SetupFileSystem]::OpenAncestry($Root, $false)) { $held.Add($handle) }
        $product = $held[-1]
        $held.Add([SetupFileSystem]::OpenClaim((Join-Path $Root '@SETUPLOCK@')))
        if ($Stop -or $RemoveData) { Stop-PackageRuntime $target $members $Stop }
        if ($RemoveData) { Remove-PackageData $product }
        # The host goes first: a removal that stopped halfway then has no host left to stop when it is run again. What the
        # uninstaller itself needs goes last.
        $support = [IO.Path]::GetDirectoryName('@UNINSTALL@')
        $runtime = @($members | Where-Object { [IO.Path]::GetDirectoryName($_.Path) -cne $support })
        $runtime = @($runtime | Where-Object { $_.Path -ceq '@HOST@' }) + @($runtime | Where-Object { $_.Path -cne '@HOST@' })
        $self = [SetupFileSystem]::Hash([IO.MemoryStream]::new([Text.Encoding]::UTF8.GetBytes($script:UninstallSource)))
        $last = @($members | Where-Object { [IO.Path]::GetDirectoryName($_.Path) -ceq $support }) + @([pscustomobject]@{Path='@UNINSTALL@';Hash=$self})
        Remove-SyncSharkMembers $target $runtime $last -Strict -BeforeLast {
            param($files, $lastFiles)
            # Refuse finalization while a declared runtime member or an unremovable support file remains.
            foreach ($file in $files) { if ([SetupFileSystem]::Exists($file.Path)) { throw ([Massdex.SyncShark.SetupMessages]::Text('uninstall.remains',[object[]]@($file.Path))) } }
            foreach ($file in $lastFiles) {
                if ([IO.File]::GetAttributes($file.Path) -band [IO.FileAttributes]::ReadOnly) { throw ([Massdex.SyncShark.SetupMessages]::Text('uninstall.readonly',[object[]]@($file.Path))) }
            }
            & $Unregister $version
        }
    } finally { foreach ($item in $held) { $item.Dispose() } }
}

$script:StopPackageHost = {
    param($verifiedCli)
    $words = '@HOSTSTOP@'.Split(' ')
    Invoke-PackageCommand $verifiedCli host.stop @words
}

if ($MyInvocation.InvocationName -ne '.') {
    $interactive = [Environment]::UserInteractive -and [Environment]::GetCommandLineArgs() -notcontains '-NonInteractive' -and
        -not ([Console]::IsInputRedirected -or [Console]::IsOutputRedirected -or [Console]::IsErrorRedirected)
    try {
        $root = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) '@PRODUCT@'
        $activeRoot = Join-Path $root '@PROGRAM@'
        Import-Module (Join-Path $activeRoot '@REGISTRATION@') -Force
        $sources = @('SetupFileSystem.cs','SetupMessages.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
        Add-Type -Path $sources -ReferencedAssemblies ([System.Xml.XmlDocument].Assembly.Location)
        [Massdex.SyncShark.SetupMessages]::Load((Join-Path $PSScriptRoot 'setup-strings.xml'))
        $script:removalMessage = 'uninstall.untouched'
        $removeData = if ($interactive) {
            $theme = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' -ErrorAction SilentlyContinue).AppsUseLightTheme
            Show-UninstallChoice ($theme -eq 0)
        } else { $false }
        if ($null -eq $removeData) { return }
        $unregister = {
            param($v)
            Invoke-SyncSharkAppRegistration $v Remove -DesktopExecutable '@DESKTOP@' -ProductRoot $root -UninstallEntry '@UNINSTALL@'
            Invoke-SyncSharkAppRegistration $v VerifyAbsent -DesktopExecutable '@DESKTOP@' -ProductRoot $root -UninstallEntry '@UNINSTALL@'
        }
        if (!$removeData) { $script:removalMessage = $null }
        $warnings = Remove-SyncSharkPackage $root $unregister $script:StopPackageHost -RemoveData:$removeData 3>&1
        if ($interactive -and $warnings) { [void][Windows.MessageBox]::Show(($warnings -join "`n"),'@TITLE@','OK','Warning') }
    }
    catch {
        if (!$interactive) { throw }
        $reason = $_.Exception.Message
        if ($script:removalMessage) { $reason = [Massdex.SyncShark.SetupMessages]::Text($script:removalMessage,[object[]]@($reason)) }
        Add-Type -AssemblyName System.Windows.Forms
        [void][Windows.Forms.MessageBox]::Show($reason,'@TITLE@','OK','Error')
        exit 1
    }
}
