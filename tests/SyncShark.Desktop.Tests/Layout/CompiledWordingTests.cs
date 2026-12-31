using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Massdex.SyncShark.Desktop.Tests.Layout;

/// <summary>Every user sentence in the Desktop assembly is owned by the text module.</summary>
public sealed class CompiledWordingTests
{
    // Non-UI literals belong to the operation that uses them, not every method of its type. A word that is also a wording,
    // such as a property name, is listed too, so the same word typed on a control is found.
    private static readonly Dictionary<string, HashSet<string>> NonUiSites = new(StringComparer.Ordinal)
    {
        ["Massdex.SyncShark.Desktop.App.InTray"] = ["--tray"],
        ["Massdex.SyncShark.Desktop.ExplorerRequest.Parse"] = ["--explorer"],
        ["Massdex.SyncShark.Desktop.Host.Contracts.StatusRead.get_Installing"] = ["unavailable"],
        ["Massdex.SyncShark.Desktop.Host.IHostClient.ReadLines"] = ["unsupported"],
        ["Massdex.SyncShark.Desktop.Host.IStructuredHost.StreamAsync"] = ["unsupported"],
        ["Massdex.SyncShark.Desktop.Host.LiveHost.GetStatusAsync"] = ["notRunning", "stopping", "unavailable"],
        ["Massdex.SyncShark.Desktop.Host.LiveHost.WithPeer"] = [".", "notRunning", "notTrusted", "stale", "unavailable", "unsupported"],
        ["Massdex.SyncShark.Desktop.Host.LiveHost.get_UnavailableReason"] = ["unavailable"],
        ["Massdex.SyncShark.Desktop.Host.LogReader.ReadHistory"] = ["malformed", "ok", "unavailable"],
        ["Massdex.SyncShark.Desktop.Host.LogReader.ReadLogs"] = ["malformed"],
        ["Massdex.SyncShark.Desktop.Host.LogReader.ReadPages"] = ["malformed"],
        ["Massdex.SyncShark.Desktop.Host.LogReader.FollowLog"] = ["malformed", "unavailable"],
        ["Massdex.SyncShark.Desktop.Host.LogReader.Wait"] = ["malformed"],
        ["Massdex.SyncShark.Desktop.Host.LogWatch.WatchStatus"] = ["malformed", "unsupported"],
        ["Massdex.SyncShark.Desktop.Host.NoticeSender.Send"] = ["stale", "unavailable"],
        ["Massdex.SyncShark.Desktop.Presentation.CommandGlyph..ctor"] = ["GlyphSize"],
        ["Massdex.SyncShark.Desktop.Presentation.CommandGlyph.Draw"] = ["DropboxIconTemplate"],
        ["Massdex.SyncShark.Desktop.Presentation.CommandGlyph.get_Device"] = ["computer"],
        ["Massdex.SyncShark.Desktop.Presentation.WorkspaceMenuItem.get_PauseChoices"] = ["pause"],
        ["Massdex.SyncShark.Desktop.Services.InstanceName.ForUser"] = [".", ".Activate", ".SingleInstance", "Global\\", "SyncSharkDesktop", "SyncSharkDesktop."],
        ["Massdex.SyncShark.Desktop.Services.SingleInstance.Forward"] = [".", "null"],
        ["Massdex.SyncShark.Desktop.Services.SingleInstance.Serve"] = ["null"],
        ["Massdex.SyncShark.Desktop.Services.ThemeService..ctor"] = ["SyncSharkDesktop", "theme.txt"],
        ["Massdex.SyncShark.Desktop.Services.ThemeService.Detect"] = ["AppsUseLightTheme", "Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize"],
        ["Massdex.SyncShark.Desktop.Services.OldAppearanceFiles.Import"] = ["status-icons.txt"],
        ["Massdex.SyncShark.Desktop.Services.TrayMenu.Build"] = ["close", "folder", "sync"],
        ["Massdex.SyncShark.Desktop.Services.TrayIconFactory.Create"] = ["StatusMark"],
        ["Massdex.SyncShark.Desktop.Services.WpfExternalActions.CopyText"] = ["Copy"],
        ["Massdex.SyncShark.Desktop.Services.WpfExternalActions.LinkName"] = ["OpenLink"],
        ["Massdex.SyncShark.Desktop.Services.WpfExternalActions.OpenLocalFolder"] = ["\"", "explorer.exe"],
        ["Massdex.SyncShark.Desktop.Themes.DesktopSizes..ctor"] = ["Border", "Column", "Margin", "Padding", "Radius"],
        ["Massdex.SyncShark.Desktop.ViewModels.Connections.ConnectionsViewModel.DisconnectAccount"] = ["ok", "partial"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FileMedia.Changed"] = ["Video"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesRow.get_Icon"] = ["delete", "folder"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesRow.get_Modified"] = ["g"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesRows..ctor"] = ["Name"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesRows.Order"] = ["Name", "Size"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel..ctor"] = ["Name"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel.Read"] = ["absent", "partial"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel.ReadChanges"] = ["stale"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel.SetOrder"] = ["Descending"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel.SetUpActions"] = ["activity", "copy", "delete"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel.get_FilterActive"] = ["Name"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel.get_ModifiedHeading"] = ["Modified"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel.get_NameHeading"] = ["Name"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel.get_SizeHeading"] = ["Size"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel.set_Search"] = ["Search"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel.set_Status"] = ["Status"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.Location.ToString"] = ["Location"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderChangeRow..cctor"] = ["both", "synced"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderChangeRow.set_Outcome"] = ["Outcome"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderNode.set_Name"] = ["Name"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderSave..ctor"] = ["Outcome"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderSave.Confirm"] = ["stale"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderTreeBrowser.set_Search"] = ["Search"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairFolders.Children"] = ["malformed"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel+RuleRow.get_PrimaryIcon"] = ["delete", "sync"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel..ctor"] = ["Account", "app", "first-sync", "keep", "off", "on"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel.AcceptRoots"] = ["keep"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel.Define"] = ["Account"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel.Filter"] = ["Search"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel.NotifySelection"] = ["Account"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel.RemovePairAsync"] = ["download", "now"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel.SaveDraft"] = ["first-sync"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel.SaveScope"] = ["stale"],
        ["Massdex.SyncShark.Desktop.ViewModels.Home.HomeHistory.set_ReadState"] = ["Progress"],
        ["Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel..ctor"] = ["Today", "unavailable"],
        ["Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel.set_Period"] = ["Period"],
        ["Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel.set_Show"] = ["Show"],
        ["Massdex.SyncShark.Desktop.ViewModels.HostConnectionStateMapper.Map"] = ["notRunning", "notTrusted", "refused", "unsupported"],
        ["Massdex.SyncShark.Desktop.ViewModels.HostOutcomeText.ForPair"] = [": ", "notRunning", "notTrusted", "ok", "unavailable"],
        ["Massdex.SyncShark.Desktop.ViewModels.HostOutcomeText.SaveFailed"] = ["failed"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticeActionDisplay..cctor"] = ["Paste", "brokenSync", "delete", "folder", "pause", "play", "sync"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticeRow.get_DetailFields"] = ["G"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticeRow.get_Subtitle"] = [": "],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel.ToRow"] = ["FailNameForbidden"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel.ReadPair"] = ["Pair"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel.ShowVisible"] = ["Pair", "Search"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel.set_Pair"] = ["Pair"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel.set_Search"] = ["Search"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.RenameForm.set_Search"] = ["Search"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.RenameRow.Update"] = ["Status"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.RenameRow.set_NewName"] = ["Status"],
        ["Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel.UpdateProgress"] = ["Progress"],
        ["Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel.get_DetailFields"] = ["Running"],
        ["Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel.get_ExactTime"] = ["G"],
        ["Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel.get_PrimaryIcon"] = ["copy"],
        ["Massdex.SyncShark.Desktop.ViewModels.Runs.RunsViewModel..ctor"] = ["Today"],
        ["Massdex.SyncShark.Desktop.ViewModels.Runs.RunsViewModel.ResetFilters"] = ["Period", "Search", "Show"],
        ["Massdex.SyncShark.Desktop.ViewModels.Runs.RunsViewModel.Selection"] = ["Running"],
        ["Massdex.SyncShark.Desktop.ViewModels.Runs.RunsViewModel.set_Period"] = ["Period"],
        ["Massdex.SyncShark.Desktop.ViewModels.Runs.RunsViewModel.set_Search"] = ["Search"],
        ["Massdex.SyncShark.Desktop.ViewModels.Runs.RunsViewModel.set_Show"] = ["Show"],
        ["Massdex.SyncShark.Desktop.ViewModels.Settings.DriveSettings.NotifyState"] = ["Status"],
        ["Massdex.SyncShark.Desktop.ViewModels.Settings.RecoveryBin.Measure"] = ["Size"],
        ["Massdex.SyncShark.Desktop.ViewModels.Settings.SettingsViewModel..ctor"] = ["Software\\Microsoft\\Windows\\CurrentVersion\\Run"],
        ["Massdex.SyncShark.Desktop.ViewModels.ShellViewModel..ctor"] = ["activity", "folder", "unavailable"],
        ["Massdex.SyncShark.Desktop.ViewModels.Tray.TrayActivityFeed.Follow"] = ["Running"],
        ["Massdex.SyncShark.Desktop.ViewModels.Tray.TrayActivityFeed.SelectRun"] = ["Idle"],
        ["Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel..ctor"] = ["Period", "Search", "Show", "Today"],
        ["Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel.get_PauseResumeGlyph"] = ["pause", "play"],
        ["Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel.set_Period"] = ["Period"],
        ["Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel.set_Search"] = ["Search"],
        ["Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel.set_Show"] = ["Show"],
        ["Massdex.SyncShark.Desktop.Views.Dialogs.ConfirmWindow..ctor"] = ["DangerIconButton"],
        ["Massdex.SyncShark.Desktop.Views.Files.FilesView.Changed"] = ["Video"],
        ["Massdex.SyncShark.Desktop.Views.Files.FilesView.Columns"] = ["TileWidth"],
        ["Massdex.SyncShark.Desktop.Views.Files.FilesView.FitPath"] = ["folder"],
        ["Massdex.SyncShark.Desktop.Views.FolderPairs.FolderTree.CreatingFolder"] = ["EditName", "PART_Header"],
        ["Massdex.SyncShark.Desktop.Views.FolderPairs.PairsView.OpenActions"] = ["Sync", "duplicate"],
        ["Massdex.SyncShark.Desktop.Views.Home.HomeView.Fit"] = ["RoomyActivityRowHeight"],
        ["Massdex.SyncShark.Desktop.Views.Shared.InlineNameBox..cctor"] = ["Cancel"],
        ["Massdex.SyncShark.Desktop.Views.Shell.MainWindow.ToggleSidebar"] = ["CollapsedRailColumn", "ExpandedRailColumn"],
        ["Massdex.SyncShark.SetupMessages.Text"] = ["']", "message[@key='", "setup-strings.xml"],
        ["SetupFileSystem.Hash"] = ["-"],
        ["SetupFileSystem.IdentityOf"] = [":", "X8"],
        ["SetupFileSystem.Information"] = ["object.invalid"],
        ["SetupFileSystem.StreamsEmpty"] = ["::$DATA"], // NTFS unnamed data stream, not display text.
        ["SyncShark.Cli.Shared.AdministratorApproval..cctor"] = ["tools"],
        ["SyncShark.Cli.Shared.AdministratorApproval.IsMissing"] = [" -Request", "-Command", "-ExecutionPolicy", "-NoProfile", "-NonInteractive", "Bypass", "Import-Module ./SyncShark.Registration.psm1; Invoke-SyncSharkApproval", "PSModulePath", "SyncShark.Registration.psm1", "WindowsPowerShell\\v1.0\\powershell.exe"],
        ["SyncShark.Cli.Shared.ReleaseMetadata..cctor"] = ["api.github.com", "github.com", "massdex/sync-shark-releases/", "repos/massdex/sync-shark-releases/"],
        ["SyncShark.Cli.Shared.ReleaseUpdates..cctor"] = ["releases/latest"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.Asset"] = ["releases/download/v"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.CheckAsync"] = ["\r\n", "SHA256SUMS", "assets", "body", "browser_download_url", "prerelease", "tag_name"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.CleanCompleted"] = ["*.complete", ".exe", "N"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.CleanCutOff"] = [".complete", "ClearLeftovers", "N"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.ClearLeftovers"] = ["ClearLeftovers", "download.lock"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.DownloadAndLaunchAsync"] = [".complete", "N", "download.lock"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.DownloadChecksumAsync"] = ["SHA256SUMS"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.Get"] = ["SyncShark-Desktop"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.get_DownloadRoot"] = ["F1B32785-6FBA-4FCF-9D55-7B8E7F157091"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.Launch"] = [".", "CommandLine", "ConnectServer", "Create", "CreateFlags", "CurrentDirectory", "ExecMethod", "Get", "InParameters", "Item", "Methods_", "ProcessId", "ProcessStartupInformation", "Properties_", "ReturnValue", "SpawnInstance_", "Value", "WbemScripting.SWbemLocator", "Win32_Process", "Win32_ProcessStartup", "\"", "root\\cimv2"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.IsSetupName"] = [".exe", "SyncShark-Setup-v"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.SetupName"] = ["-", ".exe", "SyncShark-Setup-v", "arm64", "x64"],
        ["SyncShark.Host.Presentation.ActivityAdmission.ValidQuery"] = ["Runs"],
        ["SyncShark.Host.Presentation.ActivityHistory`1.Project"] = ["Running"],
        ["SyncShark.Host.Presentation.ActivityMatch..cctor"] = ["Rename", "computer", "delete", "download", "folder"],
        ["SyncShark.Host.Presentation.ActivityMatch.Operation"] = ["Failed"],
        ["SyncShark.Host.Presentation.ActivityMatch.Shown"] = ["Runs"],
        ["SyncShark.Host.Presentation.ActivityMatch.Tried"] = ["Download", "Rename", "Upload"],
        ["SyncShark.Host.Presentation.ActivityReader.Current"] = ["Runs"],
        ["SyncShark.Host.Presentation.ActivityReader.Prime"] = ["Running", "Runs"],
        ["SyncShark.Host.Presentation.ActivityReader.Project"] = ["Running"],
        ["SyncShark.Host.Presentation.ActivityReader.ReadThrough"] = ["Running"],
        ["SyncShark.Host.Presentation.ClientText.WithService"] = ["{Service}"],
        ["SyncShark.Host.Presentation.DropboxFolderLink.File"] = ["?preview="],
        ["SyncShark.Host.Presentation.FileJob.Send"] = ["ok"],
        ["SyncShark.Host.Presentation.FirstSyncChoice.Effect"] = ["match", "respect"],
        ["SyncShark.Host.Presentation.FirstSyncChoice.OneSideText"] = ["keep", "match"],
        ["SyncShark.Host.Presentation.FolderChangeBatch.Match"] = ["malformed", "stale"],
        ["SyncShark.Host.Presentation.FolderChangeBatch.OffersChoices"] = ["both", "synced"],
        ["SyncShark.Host.Presentation.FolderChangeText.Counts"] = ["copyToDropbox", "copyToPc", "lastKnown", "removeDropbox", "removePc"],
        ["SyncShark.Host.Presentation.FolderChangeText.Explanation"] = ["copyToDropbox", "copyToPc", "malformed", "none", "removeDropbox", "removePc", "stopSync", "syncAgain"],
        ["SyncShark.Host.Presentation.FolderChangeText.Nested"] = ["copyToDropbox", "copyToPc"],
        ["SyncShark.Host.Presentation.FolderChangeText.StateName"] = ["both", "malformed", "synced"],
        ["SyncShark.Host.Presentation.FolderDraft..cctor"] = ["both", "synced"],
        ["SyncShark.Host.Presentation.FolderDraft.Broken"] = ["both"],
        ["SyncShark.Host.Presentation.FolderDraft.CurrentState"] = ["synced"],
        ["SyncShark.Host.Presentation.FolderDraft.Held"] = ["synced"],
        ["SyncShark.Host.Presentation.FolderDraft.IncludedState"] = ["both", "synced"],
        ["SyncShark.Host.Presentation.FolderDraft.Outcome"] = ["synced"],
        ["SyncShark.Host.Presentation.FolderDraft.Rows"] = ["synced"],
        ["SyncShark.Host.Presentation.FolderDraft.SetIncluded"] = ["synced"],
        ["SyncShark.Host.Presentation.FolderDraft.SideIncluded"] = ["both"],
        ["SyncShark.Host.Presentation.FolderListings.Key"] = [":"],
        ["SyncShark.Host.Presentation.FolderListings.Siblings"] = ["synced"],
        ["SyncShark.Host.Presentation.FolderSelection.Broken"] = ["both"],
        ["SyncShark.Host.Presentation.GlyphPaths.ForChange"] = ["category"],
        ["SyncShark.Host.Presentation.GlyphPaths.Load"] = ["height", "width"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Discard"] = ["delete"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Activity"] = ["activity"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Add"] = ["add"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Back"] = ["back"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Bell"] = ["bell"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_BellFilled"] = ["bellFilled"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Clock"] = ["clock"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Close"] = ["close"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Copy"] = ["copy"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Down"] = ["down"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Download"] = ["download"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Edit"] = ["edit"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Filter"] = ["filter"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_More"] = ["more"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_NewFolder"] = ["newFolder"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Next"] = ["next"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Person"] = ["person"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Phone"] = ["phone"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Play"] = ["play"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Refresh"] = ["refresh"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_RemovePair"] = ["removePair"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Search"] = ["search"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Up"] = ["up"],
        ["SyncShark.Host.Presentation.NoticeAction..cctor"] = ["both", "synced"],
        ["SyncShark.Host.Presentation.NoticeFilter.CharacterSummary"] = ["character"],
        ["SyncShark.Host.Presentation.NoticeFilter.OffersRootChoices"] = ["FailRootChanged", "RootLocalIdentityChanged"],
        ["SyncShark.Host.Presentation.NoticeFilter.get_GroupBy"] = ["character"],
        ["SyncShark.Host.Presentation.NoticeFilter.get_ReadsCharacters"] = ["FailNameForbidden"],
        ["SyncShark.Host.Presentation.NoticePreview.TooLarge"] = ["unrepresentable"],
        ["SyncShark.Host.Presentation.OtherDevices.Reported"] = ["DiskFull"],
        ["SyncShark.Host.Presentation.PairStateMapper..cctor"] = ["check", "pause", "sync"],
        ["SyncShark.Host.Presentation.PairStateMapper.Map"] = ["DiskFull", "Idle"],
        ["SyncShark.Host.Presentation.PairStateMapper.ShowsActivity"] = ["DiskFull"],
        ["SyncShark.Host.Presentation.PairStateMapper.StateText"] = ["DiskFull"],
        ["SyncShark.Host.Presentation.PreviewRead.Read"] = ["pdf", "video"],
        ["SyncShark.Host.Presentation.RenameCheck.OutcomeText"] = ["Rename"],
        ["SyncShark.Host.Presentation.RenameCheck.PartText"] = ["endsWithDot", "endsWithSpace", "reservedName"],
        ["SyncShark.Host.Presentation.RunEventText.ActionText"] = ["Failed", "Wait"],
        ["SyncShark.Host.Presentation.RunEventText.FailureKey"] = ["Failed"],
        ["SyncShark.Host.Presentation.RunEventText.IsExplorerStatusFailure"] = ["Failed"],
        ["SyncShark.Host.Presentation.RunLineText.Counts"] = ["Running"],
        ["SyncShark.Host.Presentation.RunLineText.Icon"] = ["folder"],
        ["SyncShark.Host.Presentation.RunLineText.LocalTime"] = ["ddd d MMM yyyy HH:mm"],
        ["SyncShark.Host.Presentation.RunLineText.Mark"] = ["Completed", "Paused", "Quit", "Running"],
        ["SyncShark.Host.Presentation.RunLineText.Outcome"] = ["Completed", "Failed", "Paused", "Quit", "Running"],
        ["SyncShark.Host.Presentation.RunLineText.Subtitle"] = [": "],
        ["SyncShark.Host.Presentation.RunLineText.Trigger"] = ["Requested"],
        ["XamlGeneratedNamespace.GeneratedInternalTypeHelper.CreateDelegate"] = ["_CreateDelegate"],
    };

    private static readonly HashSet<string> ResourceKeys = LoadResourceKeys();

    private static readonly HashSet<string> Wordings = ClientText.Strings.Values.ToHashSet(StringComparer.Ordinal);

    private static readonly HashSet<string> InternalNames = LoadInternalNames();

    /// <summary>No control gets a typed word or the name of a text as its text.</summary>
    [Fact]
    public void Ui_setters_do_not_receive_raw_words_or_catalog_keys()
    {
        Assert.Empty(typeof(DesktopText).Assembly.GetTypes().SelectMany(CompiledMethods.Of).SelectMany(DirectUiLiterals));
        Action<System.Windows.Controls.TextBlock> bad = target => target.Text="RunKindRepair";
        Assert.Single(DirectUiLiterals(bad.Method));
    }

    private static IEnumerable<string> DirectUiLiterals(MethodBase method)
    {
        string? literal=null;
        foreach (var (op, il, offset) in CompiledMethods.Instructions(method)) {
            if (literal != null && (op == OpCodes.Call || op == OpCodes.Callvirt) && method.Module.ResolveMethod(BitConverter.ToInt32(il,offset),method.DeclaringType?.GetGenericArguments(),method.IsGenericMethod ? method.GetGenericArguments() : null) is {} call &&
                (call.DeclaringType?.Namespace?.StartsWith("System.Windows",StringComparison.Ordinal)==true && call.Name is "set_Text" or "set_Content" or "set_Title" or "set_Header" or "set_ToolTip" or "SetName" or "SetHelpText")) yield return $"{method.DeclaringType}.{method.Name}: {literal}";
            if (op != OpCodes.Nop) literal=op==OpCodes.Ldstr ? method.Module.ResolveString(BitConverter.ToInt32(il,offset)) : null;
        }
    }

    /// <summary>Every text in the compiled app is a listed technical word or comes from the text files, and every text there has a reader.</summary>
    [Fact]
    public void No_user_sentence_is_hardcoded_outside_the_text_module()
    {
        var literals = StringLiterals(typeof(DesktopText).Assembly).ToArray();
        var offenders = Offenders(literals);
        Assert.True(offenders.Length == 0, string.Join(Environment.NewLine, offenders));
        Assert.Empty(NonUiSites.SelectMany(site => site.Value.Select(word => (Owner: site.Key, Value: word))).Except(literals));

        var app = SourceTextFenceTests.DesktopSource();
        var used = literals.Select(item => item.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(app, "*.xaml", SearchOption.AllDirectories))
            used.UnionWith(SourceTextFenceTests.CatalogKeys(System.Xml.Linq.XDocument.Load(file)));
        var generator = File.ReadAllText(Path.Combine(app, "..", "..", "ExplorerMenu", "Generate-ExplorerMenu.ps1"));
        foreach (Match key in Regex.Matches(generator, @"\$(?:text|windows)\.(\w+)")) used.Add(key.Groups[1].Value);
        // The Host, the Desktop name client wording and the Android client (the catalog's other reader) through the typed
        // ClientKey, which compiles to a number, so read their source.
        foreach (var file in Directory.EnumerateFiles(Path.Combine(app, "..", "..", "core", "SyncShark.Host"), "*.cs", SearchOption.AllDirectories).Where(AuthoredSource)
            .Concat(Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories).Where(AuthoredSource))
            .Concat(Directory.EnumerateFiles(Path.Combine(app, "..", "..", "ExplorerMenu"), "*.cs"))
            .Concat(Directory.EnumerateFiles(Path.Combine(app, "..", "SyncShark.Android"), "*.cs", SearchOption.AllDirectories).Where(AuthoredSource)))
            used.UnionWith(TypedClientKeys(File.ReadAllText(file)));
        // ActionText prefixes operation names; the settings and ignore-rule views look up enum names directly.
        used.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.Op>().SelectMany(op => new[] { "Effect" + op, "Active" + op }));
        foreach (var entry in Text.DesktopTextTests.AuditedOperations)
            used.Add((entry[2] is "Failed" ? "Failed" : (string)entry[0]) + (string)entry[1]);
        used.UnionWith(global::SyncShark.Cli.Shared.Api.PauseChoice.All.Select(choice => choice.TextKey));
        used.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.StatusIconStyle>());
        used.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.ThemeMode>());
        used.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.RenameOutcome>().Select(outcome => "Rename" + outcome));
        used.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.IgnoreRule.KindName>());
        used.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.IgnoreRule.KindName>().Select(kind => nameof(PairDraft.RuleExample) + kind));
        // The Notices filter's short reason labels: one per notice reason, which the host names by its text key.
        used.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.TextKey>().Select(reason => "NoticeShort" + reason));
        used.UnionWith(Enum.GetNames<global::SyncShark.Cli.Shared.Api.FileGroup>().Select(group => nameof(global::SyncShark.Cli.Shared.Api.FileGroup) + group));
        Assert.Empty(SourceTextFenceTests.CatalogNames(app).Except(used));
    }

    private static bool AuthoredSource(string file) =>
        !file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "obj" or "bin");

    // Comments and string or character literals are blanked first, so only code that names a ClientKey member counts as a use.
    private static readonly Regex NotCode = new(@"@""(?:""""|[^""])*""|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])+'|//[^\n]*|/\*.*?\*/", RegexOptions.Singleline);

    private static IEnumerable<string> TypedClientKeys(string source) =>
        Regex.Matches(NotCode.Replace(source, " "), @"\bClientKey\.(\w+)").Select(key => key.Groups[1].Value);

    /// <summary>A key named in a comment or a string is not a reader.</summary>
    [Fact]
    public void Only_code_counts_as_a_typed_wording_key_use()
    {
        const string source = "var a = ClientText.Get(ClientKey.Kept); // ClientKey.Gone\n/* ClientKey.Gone */ var b = \"ClientKey.Gone\"; var c = '\"'; var d = @\"ClientKey.Gone\";";
        Assert.Equal(["Kept"], TypedClientKeys(source));
    }

    private static string[] Offenders(IEnumerable<(string Owner, string Value)> literals)
    {
        var protocolValues = typeof(global::SyncShark.Dropbox.DropboxProtocol).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).ToHashSet(StringComparer.Ordinal);
        return literals
            .Where(item => !(NonUiSites.TryGetValue(item.Owner, out var words) && words.Contains(item.Value)))
            .Where(item => !(item.Owner == typeof(global::SyncShark.Host.Presentation.FileTypes).FullName + ".FromExtension" && Regex.IsMatch(item.Value, @"^\.[a-z0-9]+$")))
            .Where(item => IsUserVisible(item.Value) && !(item.Owner == typeof(RunEventText).FullName + "." + nameof(RunEventText.ActionText) &&
                protocolValues.Contains(item.Value)))
            .Select(item => item.Owner + ": " + item.Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>A pinned word is allowed in its own operation and flagged anywhere else.</summary>
    [Fact]
    public void A_pinned_word_is_allowed_only_in_its_own_operation()
    {
        var (type, word) = (typeof(PairStateMapper).FullName!, "pause");
        Assert.Empty(Offenders([(type + "..cctor", word)]));
        Assert.Single(Offenders([(type + ".Elsewhere", word)]));
    }

    /// <summary>The rule tells a sentence for the user from drawing data.</summary>
    [Fact]
    public void The_string_classifier_rejects_new_wording_and_non_ui_text()
    {
        Assert.True(IsUserVisible("A newly invented user sentence."));
        Assert.True(IsUserVisible("Retry!"));
        Assert.All(new[] { "Retry", "Cancel", "Save", "Delete", "Rename", "Settings" }, word => Assert.True(IsUserVisible(word), word));
        Assert.True(IsUserVisible(@"Folder C:\Files"));
        Assert.True(IsUserVisible("Total = 3 files"));
        Assert.True(IsUserVisible("Bogus!"));
        Assert.True(IsUserVisible("Retry / try again."));
        Assert.True(IsUserVisible("?"));
        Assert.False(IsUserVisible("M 0 0 L 10 10"));
    }

    private static bool IsUserVisible(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        if (IsNonUiPath(value) ||
            value.StartsWith(", ", StringComparison.Ordinal))
        {
            return false;
        }

        if ((ResourceKeys.Contains(value) || InternalNames.Contains(value)) && !Wordings.Contains(value))
        {
            return false;
        }

        if (value.Contains(' '))
        {
            return !Regex.IsMatch(value, @"^[MmLlHhVvCcSsQqTtAaZz0-9 .,+\-]+$");
        }

        return true;
    }

    private static bool IsNonUiPath(string value)
    {
        return value.StartsWith("/", StringComparison.Ordinal) ||
               value.StartsWith("\\", StringComparison.Ordinal) ||
               value.StartsWith("Themes/", StringComparison.Ordinal) ||
               value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
               value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
               value.StartsWith("pack:", StringComparison.OrdinalIgnoreCase) ||
               value.Contains(";component", StringComparison.Ordinal) ||
               value.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
               value.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase);
    }

    private static HashSet<string> LoadResourceKeys()
    {
        var assembly = typeof(DesktopText).Assembly;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in new[] { "SyncShark.ClientStrings.json", "SyncShark.ClientStringsWindows.json" })
        {
            using var stream = assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException(name);
            using var document = JsonDocument.Parse(stream);
            keys.UnionWith(document.RootElement.EnumerateObject().Select(p => p.Name));
        }
        using var catalog=global::SyncShark.Core.Contracts.EmbeddedJson.Load(typeof(global::SyncShark.Core.Contracts.PairDef).Assembly,"SyncShark.EngineCli.json");
        keys.UnionWith(catalog.RootElement.GetProperty("operations").EnumerateArray().Select(row=>row.GetProperty("method").GetString()!));
        return keys;
    }

    private static HashSet<string> LoadInternalNames()
    {
        var names = new HashSet<string>(Enum.GetNames<global::SyncShark.Core.Contracts.Op>(),StringComparer.Ordinal);
        names.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.ThemeMode>());
        foreach (var type in typeof(DesktopText).Assembly.GetTypes())
        {
            names.Add(type.Name);
            if (type.FullName is not null)
            {
                names.Add(type.FullName);
            }

            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic |
                                                        BindingFlags.Instance | BindingFlags.Static |
                                                        BindingFlags.DeclaredOnly))
            {
                names.Add(property.Name);
            }

            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic |
                                                 BindingFlags.Instance | BindingFlags.Static |
                                                 BindingFlags.DeclaredOnly))
            {
                names.Add(field.Name);
            }
        }

        return names;
    }

    private static IEnumerable<(string Owner, string Value)> StringLiterals(Assembly assembly)
    {
        foreach (var type in assembly.GetTypes())
        {
            if (type == typeof(global::SyncShark.Dropbox.DropboxProtocol) || type.DeclaringType == typeof(global::SyncShark.Dropbox.DropboxProtocol)) continue;
            // The linked updater and approval still emit Desktop diagnostics; the wire protocol does not.
            if (type.Namespace is "SyncShark.Cli.Shared" or "SyncShark.Cli.Shared.Api" &&
                (type.DeclaringType ?? type) != typeof(global::SyncShark.Cli.Shared.AdministratorApproval) &&
                (type.DeclaringType ?? type) != typeof(global::SyncShark.Cli.Shared.ReleaseUpdates) &&
                (type.DeclaringType ?? type) != typeof(global::SyncShark.Cli.Shared.ReleaseMetadata)) continue;
            foreach (var method in CompiledMethods.Of(type))
            {
                if (type == typeof(ExplorerHandlers) && method.Name == ".cctor") continue; // Generated from the UI command catalog.
                if (method.Name is "PrintMembers" or "InitializeComponent" ||
                    method.Name == nameof(ToString) && type.Name.StartsWith("<>f__AnonymousType", StringComparison.Ordinal))
                {
                    continue;
                }

                var site = type.FullName + "." + method.Name;
                // Async state machines, lambdas and local functions keep the source operation in angle brackets.
                var operation = Regex.Match(site, @"<([\w.-]+)>");
                if (operation.Success && site.IndexOf('<') > 0) site = site[..(site.IndexOf('<') - 1)] + "." + operation.Groups[1].Value.Replace("-ctor", ".ctor", StringComparison.Ordinal);
                foreach (var value in MethodLiterals(method))
                {
                    if (!(value == " { " && method.Name == "ToString" && method.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute))))
                        yield return (site, value);
                }
            }
        }
    }

    private static IEnumerable<string> MethodLiterals(MethodBase method)
    {
        foreach (var (opCode, il, operandStart) in CompiledMethods.Instructions(method))
        {
            if (opCode.Value == OpCodes.Ldstr.Value && operandStart + 4 <= il.Length)
            {
                var token = BitConverter.ToInt32(il, operandStart);
                string? value = null;
                try
                {
                    value = method.Module.ResolveString(token);
                }
                catch (ArgumentException)
                {
                    // A malformed or non-string token is not a literal.
                }

                if (value is not null)
                {
                    yield return value;
                }
            }

        }
    }
}
