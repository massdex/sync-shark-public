using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using System.Text.RegularExpressions;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Tests.Layout;

/// <summary>
/// Compiled checks: every user sentence in the Desktop assembly is owned by the text
/// module, and the designated module dependency direction is respected.
/// </summary>
public sealed class DesktopCompiledFencesTests
{
    // Non-UI literals belong to the operation that uses them, not every method of its type.
    private static readonly Dictionary<string, HashSet<string>> NonUiSites = new(StringComparer.Ordinal)
    {
        ["Massdex.SyncShark.Desktop.App.OnStartup"] = ["--tray"],
        ["Massdex.SyncShark.Desktop.ExplorerRequest.Parse"] = ["--explorer"],
        ["Massdex.SyncShark.Desktop.Host.Contracts.StatusRead.get_Installing"] = ["unavailable"],
        ["Massdex.SyncShark.Desktop.Host.Fake.FakeHostClient.StartLiveAutoSyncAndRepair"] = ["Automatic", "InProgress", "Requested", "pair-design", "run-design-live-autosync", "run-design-live-repair"],
        ["Massdex.SyncShark.Desktop.Host.Fake.FakeHostState.NotServing"] = ["notReady"],
        ["Massdex.SyncShark.Desktop.Host.Fake.FakeHostState.Unreachable"] = ["notRunning", "notTrusted", "unavailable", "unsupported"],
        ["Massdex.SyncShark.Desktop.Host.Fake.FakeRunService.EmitLiveAutoSyncAsync"] = ["Ended", "InProgress"],
        ["Massdex.SyncShark.Desktop.Host.Fake.FakeRunService.EmitLiveLine"] = [":0"],
        ["Massdex.SyncShark.Desktop.Host.Fake.FakeRunService.HistoryTarget"] = [":0"],
        ["Massdex.SyncShark.Desktop.Host.Fake.FakeRunService.ListLogsAsync"] = ["ok"],
        ["Massdex.SyncShark.Desktop.Host.Fake.FakeRunService.PairAbsent"] = ["absent"],
        ["Massdex.SyncShark.Desktop.Host.Fake.FakeRunService.ReadPageAsync"] = ["missing", "ok", "refused"],
        ["Massdex.SyncShark.Desktop.Host.Fake.FakeStatusReader.GetStatusAsync"] = ["fake-host", "ok", "refused"],
        ["Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost.Apply"] = ["N", "absent", "keep", "match", "ok", "refused", "stale", "unsupported"],
        ["Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost.Call"] = ["notRunning"],
        ["Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost.FolderBatch"] = ["both", "copyToDropbox", "copyToPc", "none", "notKnown", "ok", "removeDropbox", "removePc", "stopSync", "syncAgain", "synced"],
        ["Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost.Notices"] = ["character", "ok"],
        ["Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost.PairFacts"] = ["Acting", "Idle"],
        ["Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost.Scope"] = ["both", "none", "notKnown", "stopSync", "synced"],
        ["Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost.StreamAsync"] = ["absent", "ok"],
        ["Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost.UpdatePair"] = ["off", "ok", "on", "refused"],
        ["Massdex.SyncShark.Desktop.Host.IHostClient.ListLogsAsync"] = ["unsupported"],
        ["Massdex.SyncShark.Desktop.Host.IHostClient.ReadLines"] = ["unsupported"],
        ["Massdex.SyncShark.Desktop.Host.IStructuredHost.StreamAsync"] = ["unsupported"],
        ["Massdex.SyncShark.Desktop.Host.LiveHost.BindNoticeAction"] = ["stale", "unavailable"],
        ["Massdex.SyncShark.Desktop.Host.LiveHost.GetRecentRunsAsync"] = ["ok"],
        ["Massdex.SyncShark.Desktop.Host.LiveHost.GetStatusAsync"] = ["notRunning", "stopping", "unavailable"],
        ["Massdex.SyncShark.Desktop.Host.LiveHost.ReadLines"] = ["malformed"],
        ["Massdex.SyncShark.Desktop.Host.LiveHost.SpanKey"] = [":"],
        ["Massdex.SyncShark.Desktop.Host.LiveHost.StartHostAsync"] = ["--notify-ready", "1", "Sync Shark.exe"],
        ["Massdex.SyncShark.Desktop.Host.LogReader.WatchLog"] = ["malformed", "unavailable", "unsupported"],
        ["Massdex.SyncShark.Desktop.Host.LiveHost.WithPeer"] = [".", "notRunning", "notTrusted", "stale", "unavailable", "unsupported"],
        ["Massdex.SyncShark.Desktop.Host.LiveHost.get_UnavailableReason"] = ["unavailable"],
        ["Massdex.SyncShark.Desktop.Presentation.CommandGlyph.SetIcon"] = ["DropboxIconTemplate"],
        ["Massdex.SyncShark.Desktop.Presentation.WorkspaceMenuItem.get_PauseChoices"] = ["pause"],
        ["Massdex.SyncShark.Desktop.Services.DropboxFolderLink.File"] = ["?preview="],
        ["Massdex.SyncShark.Desktop.Services.InstanceName.ForUser"] = [".", ".Activate", ".SingleInstance", "SyncSharkDesktop", "SyncSharkDesktop."],
        ["Massdex.SyncShark.Desktop.Services.ThemeService..ctor"] = ["SyncSharkDesktop", "theme.txt"],
        ["Massdex.SyncShark.Desktop.Services.ThemeService.ImportChoices"] = ["status-icons.txt"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.Asset"] = ["github.com", "massdex/sync-shark-releases"],
        ["SyncShark.Cli.Shared.ReleaseUpdates..cctor"] = ["api.github.com", "repos/massdex/sync-shark-releases/releases/latest"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.CheckAsync"] = ["\r\n", "SHA256SUMS", "assets", "body", "browser_download_url", "prerelease", "tag_name"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.CleanCompleted"] = ["*.complete", ".exe", "N"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.DownloadAndLaunchAsync"] = [".complete", "F1B32785-6FBA-4FCF-9D55-7B8E7F157091", "N", "download.lock"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.DownloadChecksumAsync"] = ["SHA256SUMS"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.Get"] = ["SyncShark-Desktop"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.Launch"] = ["\"", ".", "CommandLine", "ConnectServer", "Create", "CreateFlags", "CurrentDirectory", "ExecMethod_", "Get", "InParameters", "Methods_", "ProcessId", "ProcessStartupInformation", "ReturnValue", "SpawnInstance_", "WbemScripting.SWbemLocator", "Win32_Process", "Win32_ProcessStartup"],
        ["SyncShark.Cli.Shared.ReleaseUpdates.SetupName"] = ["-", ".exe", "SyncShark-Setup-v", "arm64", "x64"],
        ["Massdex.SyncShark.Desktop.Services.SingleInstance.Forward"] = [".", "null"],
        ["Massdex.SyncShark.Desktop.Services.SingleInstance.Serve"] = ["null"],
        ["Massdex.SyncShark.Desktop.Services.ThemeService.Detect"] = ["AppsUseLightTheme"],
        ["Massdex.SyncShark.Desktop.Services.TrayController.BuildMenu"] = ["close", "folder", "sync"],
        ["Massdex.SyncShark.Desktop.Services.TrayIconFactory.Create"] = ["StatusMark"],
        ["Massdex.SyncShark.Desktop.Services.WpfExternalActions..cctor"] = ["Sync Shark Desktop.exe"],
        ["Massdex.SyncShark.Desktop.Services.WpfExternalActions.OpenLocalFolder"] = ["\"", "explorer.exe"],
        ["Massdex.SyncShark.Desktop.Services.WpfExternalActions.get_DesktopCommand"] = ["\"", "Sync Shark Desktop.exe"],
        ["Massdex.SyncShark.Desktop.Services.WpfExternalActions.get_StartupCommand"] = [" --tray"],
        ["Massdex.SyncShark.Desktop.ViewModels.Connections.ConnectionsViewModel..ctor"] = ["ok"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesRow.get_Icon"] = ["delete", "folder"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesRow.get_Modified"] = ["g"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel+FileAction.Send"] = ["absent", "notReady", "ok", "unsupported"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel.LoadPreview"] = ["pdf", "video"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel.Read"] = ["absent", "stale"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel.SetUpActions"] = ["copy", "delete"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderChangeRow..cctor"] = ["both", "synced"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderSave.Confirm"] = ["stale"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel+RuleRow.get_PrimaryIcon"] = ["delete", "sync"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel..ctor"] = ["app", "first-sync", "keep", "off", "on"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel.AcceptRoots"] = ["keep"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel.Children"] = ["malformed"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel.RemovePairAsync"] = ["download", "now"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel.SaveDraft"] = ["first-sync"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel.SaveScope"] = ["stale"],
        ["Massdex.SyncShark.Desktop.ViewModels.FreshnessGate.ReadHistoryAsync"] = ["malformed", "ok", "unavailable"],
        ["Massdex.SyncShark.Desktop.ViewModels.FreshnessGate.ReadLogsAsync"] = ["malformed"],
        ["Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel..ctor"] = ["unavailable"],
        ["Massdex.SyncShark.Desktop.ViewModels.HostConnectionStateMapper.Map"] = ["notRunning", "notTrusted", "refused", "unsupported"],
        ["Massdex.SyncShark.Desktop.ViewModels.HostOutcomeText.SaveFailed"] = ["failed"],
        ["Massdex.SyncShark.Desktop.ViewModels.HostOutcomeText.ForPair"] = [": ", "notRunning", "notTrusted", "ok", "unavailable"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticeActionDisplay..cctor"] = ["brokenSync", "delete", "folder", "pause", "play", "sync"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticeQuery.ReadFailure"] = ["notReady", "notRunning", "notTrusted", "unavailable", "unsupported"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticeRow.get_DetailFields"] = ["G"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticeRow.get_Subtitle"] = [": "],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel..ctor"] = ["both"],
        ["Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel.get_ExactTime"] = ["G"],
        ["Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel.get_PrimaryIcon"] = ["copy"],
        ["Massdex.SyncShark.Desktop.ViewModels.Runs.RunsViewModel.get_PeriodText"] = [" \u2013 ", ": "],
        ["Massdex.SyncShark.Desktop.ViewModels.ShellViewModel..ctor"] = ["activity", "folder", "unavailable"],
        ["Massdex.SyncShark.Desktop.ViewModels.Tray.TrayPairItem.get_MenuLabel"] = [" (", ")"],
        ["Massdex.SyncShark.Desktop.ViewModels.Tray.TrayActivityFeed.SelectRun"] = ["Idle"],
        ["Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel.get_PauseResumeGlyph"] = ["pause", "play"],
        ["Massdex.SyncShark.Desktop.Presentation.CommandGlyph..ctor"] = ["GlyphSize"],
        ["Massdex.SyncShark.Desktop.Themes.DesktopSizes..ctor"] = ["Border", "Column", "Margin", "Padding", "Radius"],
        ["Massdex.SyncShark.Desktop.Views.Dialogs.ConfirmWindow..ctor"] = ["DangerIconButton"],
        ["Massdex.SyncShark.Desktop.Views.Files.FilesView.Columns"] = ["TileWidth"],
        ["Massdex.SyncShark.Desktop.Views.Files.FilesView.FitPath"] = ["folder"],
        ["Massdex.SyncShark.Desktop.Views.FolderPairs.FolderTree.CreatingFolder"] = ["EditName", "ItemsHost", "PART_Header"],
        ["Massdex.SyncShark.Desktop.Views.FolderPairs.PairHeaderConverter.Convert"] = ["computer"],
        ["Massdex.SyncShark.Desktop.Views.FolderPairs.PairsView.OpenActions"] = ["duplicate"],
        ["Massdex.SyncShark.Desktop.Views.Home.HomeView.Fit"] = ["RoomyActivityRowHeight"],
        ["Massdex.SyncShark.Desktop.Views.Shell.MainWindow.ToggleSidebar"] = ["CollapsedRailColumn", "ExpandedRailColumn"],
        ["Massdex.SyncShark.SetupMessages.Text"] = ["']", "message[@key='", "setup-strings.xml"],
        ["SetupFileSystem.IdentityOf"] = [":", "X8"],
        ["SetupFileSystem.Hash"] = ["-"],
        ["SetupFileSystem.Information"] = ["object.invalid"],
        ["SetupFileSystem.StreamsEmpty"] = ["::$DATA"], // NTFS unnamed data stream, not display text.
        ["SyncShark.Host.Presentation.ActivityMatch..cctor"] = ["computer", "delete", "download", "folder"],
        ["SyncShark.Host.Presentation.FirstSyncChoice..cctor"] = ["keep", "match", "respect"],
        ["SyncShark.Host.Presentation.FirstSyncChoice.DiffersValue"] = ["newest"],
        ["SyncShark.Host.Presentation.FirstSyncChoice.Effect"] = ["match", "respect"],
        ["SyncShark.Host.Presentation.FirstSyncChoice.OneSideText"] = ["keep", "match"],
        ["SyncShark.Host.Presentation.FirstSyncChoice.Policy"] = ["keep", "match"],
        ["SyncShark.Host.Presentation.FirstSyncChoice.get_DefaultOneSide"] = ["keep", "match", "respect"],
        ["SyncShark.Host.Presentation.FolderChangeBatch.Match"] = ["malformed", "stale"],
        ["SyncShark.Host.Presentation.FolderChangeBatch.OffersChoices"] = ["both", "synced"],
        ["SyncShark.Host.Presentation.FolderChangeText.Counts"] = ["lastKnown", "notKnown", "removeDropbox", "removePc"],
        ["SyncShark.Host.Presentation.FolderChangeText.Explanation"] = ["copyToDropbox", "copyToPc", "malformed", "none", "removeDropbox", "removePc", "stopSync", "syncAgain"],
        ["SyncShark.Host.Presentation.FolderChangeText.LocalOnlyFailure"] = ["refused"],
        ["SyncShark.Host.Presentation.FolderChangeText.StateName"] = ["both", "malformed", "synced"],
        ["SyncShark.Host.Presentation.FolderDraft.BeforeDraft"] = ["synced"],
        ["SyncShark.Host.Presentation.FolderDraft.Broken"] = ["both"],
        ["SyncShark.Host.Presentation.FolderDraft.CurrentState"] = ["synced"],
        ["SyncShark.Host.Presentation.FolderDraft.IndexStaged"] = ["synced"],
        ["SyncShark.Host.Presentation.FolderDraft.IncludedState"] = ["both", "synced"],
        ["SyncShark.Host.Presentation.FolderDraft.SetIncluded"] = ["both", "synced"],
        ["SyncShark.Host.Presentation.FolderDraft.SideTick"] = ["both"],
        ["SyncShark.Host.Presentation.FolderDraft.Stage"] = ["both"],
        ["SyncShark.Host.Presentation.FolderDraft.Tick"] = ["synced"],
        ["SyncShark.Host.Presentation.FolderListings.ContainsFolder"] = [":"],
        ["SyncShark.Host.Presentation.FolderListings.Get"] = [":"],
        ["SyncShark.Host.Presentation.FolderListings.Siblings"] = ["local:", "remote:", "synced"],
        ["SyncShark.Host.Presentation.FolderSelection.Broken"] = ["both"],
        ["SyncShark.Host.Presentation.FolderSelection.StageUnchanged"] = ["synced"],
        ["SyncShark.Host.Presentation.GlyphPaths.ForChange"] = ["category"],
        ["SyncShark.Host.Presentation.GlyphPaths.Load"] = ["height", "width"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Discard"] = ["delete"],
        ["SyncShark.Host.Presentation.GlyphPaths.get_Download"] = ["download"],
        ["SyncShark.Host.Presentation.NoticeFilter.CharacterSummary"] = ["character"],
        ["SyncShark.Host.Presentation.NoticeFilter.OffersRootChoices"] = ["FailRootChanged", "RootLocalIdentityChanged"],
        ["SyncShark.Host.Presentation.NoticeFilter.get_GroupBy"] = ["character"],
        ["SyncShark.Host.Presentation.NoticeFilter.get_ReadsCharacters"] = ["FailNameForbidden"],
        ["SyncShark.Host.Presentation.NoticePreview.TooLarge"] = ["unrepresentable"],
        ["SyncShark.Host.Presentation.PairStateMapper..cctor"] = ["check", "pause", "sync"],
        ["SyncShark.Host.Presentation.PairStateMapper.Map"] = ["DiskFull", "Idle"],
        ["SyncShark.Host.Presentation.PairStateMapper.ShowsActivity"] = ["DiskFull"],
        ["SyncShark.Host.Presentation.PairStateMapper.StateText"] = ["DiskFull"],
        ["SyncShark.Host.Presentation.RenameCheck.PartText"] = ["endsWithDot", "endsWithSpace", "reservedName"],
        ["SyncShark.Host.Presentation.RunLineText.Icon"] = ["folder"],
        ["SyncShark.Host.Presentation.RunLineText.LocalTime"] = ["ddd d MMM yyyy HH:mm"],
        ["SyncShark.Host.Presentation.RunLineText.Subtitle"] = [": "],
        ["SyncShark.Host.Presentation.RunLineText.Trigger"] = ["Requested"],
        ["XamlGeneratedNamespace.GeneratedInternalTypeHelper.CreateDelegate"] = ["_CreateDelegate"],
    };

    private static readonly HashSet<string> ResourceKeys = LoadResourceKeys();

    private static readonly HashSet<string> InternalNames = LoadInternalNames();

    private static readonly Dictionary<short, OpCode> OpCodeMap = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(opCode => opCode.Value);

    [Fact]
    public void Ui_setters_do_not_receive_raw_words_or_catalog_keys()
    {
        Assert.Empty(typeof(DesktopText).Assembly.GetTypes().SelectMany(Methods).SelectMany(DirectUiLiterals));
        Action<System.Windows.Controls.TextBlock> bad = target => target.Text="RunKindRepair";
        Assert.Single(DirectUiLiterals(bad.Method));
    }

    private static IEnumerable<string> DirectUiLiterals(MethodBase method)
    {
        string? literal=null;
        foreach (var (op, il, offset) in Instructions(method)) {
            if (literal != null && (op == OpCodes.Call || op == OpCodes.Callvirt) && method.Module.ResolveMethod(BitConverter.ToInt32(il,offset),method.DeclaringType?.GetGenericArguments(),method.IsGenericMethod ? method.GetGenericArguments() : null) is {} call &&
                (call.DeclaringType?.Namespace?.StartsWith("System.Windows",StringComparison.Ordinal)==true && call.Name is "set_Text" or "set_Content" or "set_Title" or "set_Header" or "set_ToolTip" or "SetName" or "SetHelpText")) yield return $"{method.DeclaringType}.{method.Name}: {literal}";
            if (op != OpCodes.Nop) literal=op==OpCodes.Ldstr ? method.Module.ResolveString(BitConverter.ToInt32(il,offset)) : null;
        }
    }

    [Fact]
    public void Only_the_house_owner_constructs_fenced_controls()
    {
        var assembly = typeof(DesktopText).Assembly;
        var violations = assembly.GetTypes().SelectMany(Methods).SelectMany(m => RawConstructions(m).Select(t => $"{m.DeclaringType}.{m.Name}: {t}"));
        Assert.Empty(violations);
        Func<object> raw = () => new System.Windows.Controls.ContextMenu();
        Assert.Contains(typeof(System.Windows.Controls.ContextMenu), RawConstructions(raw.Method));
    }

    private static readonly Lazy<HashSet<Type>> HouseOwners = new(() => SourceTextFenceTests.WorkspaceStyles(Path.Combine(SourceTextFenceTests.DesktopSource(),"Themes","Workspace.xaml")).Values.Where(t=>t.Assembly==typeof(DesktopText).Assembly).ToHashSet());

    private static IEnumerable<Type> RawConstructions(MethodBase method)
    {
        foreach (var (op, il, offset) in Instructions(method))
        {
            if (op != OpCodes.Newobj && !(op == OpCodes.Call && method.IsConstructor)) continue;
            if (method.Module.ResolveMethod(BitConverter.ToInt32(il, offset), method.DeclaringType?.GetGenericArguments(),
                method.IsGenericMethod ? method.GetGenericArguments() : null) is not ConstructorInfo ctor || ctor.DeclaringType is not {} type) continue;
            if (typeof(System.Windows.Forms.ToolStripDropDownMenu).IsAssignableFrom(type) || typeof(System.Windows.Forms.ToolStripMenuItem).IsAssignableFrom(type)) { yield return type; continue; }
            if (!SourceTextFenceTests.HouseKind(type)) continue;
            var owner = typeof(global::Massdex.SyncShark.Desktop.Presentation.WorkspaceMenuItem);
            if (method.DeclaringType == owner && (type == owner || type == typeof(System.Windows.Controls.ContextMenu) || op == OpCodes.Call && type == owner.BaseType)) continue;
            if (op == OpCodes.Call && method.DeclaringType is {} derived && derived.BaseType == type && HouseOwners.Value.Contains(derived)) continue;
            yield return type;
        }
    }

    [Fact]
    public void No_user_sentence_is_hardcoded_outside_the_text_module()
    {
        var literals = StringLiterals(typeof(DesktopText).Assembly).ToArray();
        var offenders = Offenders(literals);
        Assert.True(offenders.Length == 0, string.Join(Environment.NewLine, offenders));

        var app = SourceTextFenceTests.DesktopSource();
        var used = literals.Where(item => !item.Owner.Contains(".Host.Fake.", StringComparison.Ordinal))
            .Select(item => item.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(app, "*.xaml", SearchOption.AllDirectories))
            used.UnionWith(SourceTextFenceTests.CatalogKeys(System.Xml.Linq.XDocument.Load(file)));
        var generator = File.ReadAllText(Path.Combine(app, "..", "..", "ExplorerMenu", "Generate-ExplorerMenu.ps1"));
        foreach (Match key in Regex.Matches(generator, @"\$text\.(\w+)")) used.Add(key.Groups[1].Value);
        // Shared presentation, the Desktop name client wording and the Android client (the catalog's other reader) through the typed
        // ClientKey, which compiles to a number, so read their source.
        foreach (var file in Directory.EnumerateFiles(Path.Combine(app, "..", "..", "core", "SyncShark.Host", "Presentation"), "*.cs")
            .Concat(Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories).Where(AuthoredSource))
            .Concat(Directory.EnumerateFiles(Path.Combine(app, "..", "SyncShark.Android"), "*.cs", SearchOption.AllDirectories).Where(AuthoredSource)))
            used.UnionWith(TypedClientKeys(File.ReadAllText(file)));
        // ActionText prefixes operation names; the settings and ignore-rule views look up enum names directly.
        used.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.Op>().SelectMany(op => new[] { "Effect" + op, "Active" + op }));
        foreach (var entry in Text.DesktopTextTests.AuditedOperations)
            used.Add((entry[2] is "Failed" ? "Failed" : (string)entry[0]) + (string)entry[1]);
        used.UnionWith(global::SyncShark.Cli.Shared.Api.PauseChoice.All.Select(choice => choice.TextKey));
        used.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.StatusIconStyle>());
        used.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.RenameOutcome>().Select(outcome => "Rename" + outcome));
        used.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.IgnoreRule.KindName>());
        // The Notices filter's short reason labels: one per notice reason, which the host names by its text key.
        used.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.TextKey>().Select(reason => "NoticeShort" + reason));
        used.UnionWith(Enum.GetNames<global::SyncShark.Cli.Shared.Api.FileGroup>().Select(group => nameof(global::SyncShark.Cli.Shared.Api.FileGroup) + group));
        using var catalog = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(app, "..", "..", "core", "SyncShark.Host", "Presentation", "desktop-strings.json")));
        Assert.Empty(catalog.RootElement.EnumerateObject().Select(key => key.Name).Except(used));
    }

    private static bool AuthoredSource(string file) =>
        !file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "obj" or "bin");

    // Comments and string or character literals are blanked first, so only code that names a ClientKey member counts as a use.
    private static readonly Regex NotCode = new(@"@""(?:""""|[^""])*""|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])+'|//[^\n]*|/\*.*?\*/", RegexOptions.Singleline);

    private static IEnumerable<string> TypedClientKeys(string source) =>
        Regex.Matches(NotCode.Replace(source, " "), @"\bClientKey\.(\w+)").Select(key => key.Groups[1].Value);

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

    [Fact]
    public void The_string_classifier_rejects_new_wording_and_non_ui_text()
    {
        Assert.True(IsUserVisible("A newly invented user sentence."));
        Assert.True(IsUserVisible("Retry!"));
        Assert.True(IsUserVisible("Bogus!"));
        Assert.True(IsUserVisible("Retry / try again."));
        Assert.True(IsUserVisible("?"));
        Assert.False(IsUserVisible("M 0 0 L 10 10"));
    }

    [Fact]
    public void The_compiled_dependency_direction_is_respected()
    {
        var assembly = typeof(PairsViewModel).Assembly;
        var violations = new List<string>();
        foreach (var type in assembly.GetTypes())
        {
            var source = NamespaceOf(type);
            foreach (var dependency in Dependencies(type))
            {
                var target = NamespaceOf(dependency);
                if (type == typeof(global::Massdex.SyncShark.Desktop.Services.ThemeService) && dependency == typeof(global::SyncShark.Core.Store.LaunchAppearance)) continue;
                if (!IsAllowedDependency(source,target))
                {
                    violations.Add(source + " -> " + target + " (" + type.FullName + ")");
                }
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void The_dependency_rule_has_passing_and_failing_fixtures()
    {
        Assert.True(IsAllowedDependency("Massdex.SyncShark.Desktop.ViewModels",
            "Massdex.SyncShark.Desktop.Host"));
        Assert.False(IsAllowedDependency("Massdex.SyncShark.Desktop.Text",
            "Massdex.SyncShark.Desktop.ViewModels"));
        Assert.False(IsAllowedDependency("Massdex.SyncShark.Desktop.ViewModels",
            "Massdex.SyncShark.Desktop.Views"));
        Assert.False(IsAllowedDependency("Massdex.SyncShark.Desktop.Services",
            "Massdex.SyncShark.Desktop.Host.Fake"));
        Assert.True(IsAllowedDependency("Massdex.SyncShark.Desktop.ViewModels", "SyncShark.Core.Contracts"));
        Assert.False(IsAllowedDependency("Massdex.SyncShark.Desktop.ViewModels", "SyncShark.Core.Store"));
        Assert.False(IsAllowedDependency("Massdex.SyncShark.Desktop.Host", "SyncShark.Core.Loop"));
    }

    [Fact]
    public void A_method_body_only_operation_reference_is_seen()
    {
        var dependencies = Dependencies(typeof(BodyCaller));
        Assert.Contains(typeof(BodyTarget), dependencies);
        Assert.Contains(typeof(GenericArgument), dependencies);
        Assert.Contains(typeof(FieldValue), dependencies);
        Assert.Contains(typeof(ReturnValue), dependencies);
        Assert.Contains(typeof(ParameterValue), dependencies);
    }

    private sealed class GenericArgument;
    private sealed class FieldValue;
    private sealed class ReturnValue;
    private sealed class ParameterValue;

    private static class BodyTarget
    {
        internal static readonly FieldValue Field = new();
        internal static ReturnValue Touch<T>(ParameterValue? value)
        {
            return new();
        }
    }

    private static class BodyCaller
    {
        internal static void Call()
        {
            GC.KeepAlive(BodyTarget.Field);
            BodyTarget.Touch<GenericArgument>(null);
        }
    }

    private static bool IsUserVisible(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        if (IsNonUiPath(value) || value.Contains(" = ") ||
            value.StartsWith(", ", StringComparison.Ordinal))
        {
            return false;
        }

        if (ResourceKeys.Contains(value) || InternalNames.Contains(value))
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
               value.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) ||
               value.Contains('\\');
    }

    private static HashSet<string> LoadResourceKeys()
    {
        var assembly = typeof(DesktopText).Assembly;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in new[] { "SyncShark.DesktopStrings.json", "Massdex.SyncShark.Desktop.Host.Fake.fake-strings.json" })
        {
            using var stream = assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException(name);
            using var document = JsonDocument.Parse(stream);
            keys.UnionWith(document.RootElement.EnumerateObject().Select(p => p.Name));
        }
        using var catalog=global::SyncShark.Core.Contracts.CliCatalogResource.Load(typeof(global::SyncShark.Core.Contracts.PairDef).Assembly,"SyncShark.EngineCli.json");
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

    private static bool IsAllowedDependency(string source, string target)
    {
        // The launch reader is the only non-contract dependency, checked by exact type above.
        if (Regex.IsMatch(target, @"^SyncShark\.Core(\.|$)"))
        {
            return Regex.IsMatch(target, @"^SyncShark\.Core\.Contracts(\.|$)");
        }

        if (!target.StartsWith("Massdex.SyncShark.Desktop", StringComparison.Ordinal))
        {
            return true;
        }

        if (source == target || target.StartsWith(source + ".", StringComparison.Ordinal) ||
            source.StartsWith(target + ".", StringComparison.Ordinal))
        {
            return true;
        }

        if (source.StartsWith("Massdex.SyncShark.Desktop.Text", StringComparison.Ordinal))
        {
            return target.StartsWith("Massdex.SyncShark.Desktop.Text", StringComparison.Ordinal);
        }

        if (source.StartsWith("Massdex.SyncShark.Desktop.Host", StringComparison.Ordinal))
        {
            return !target.StartsWith("Massdex.SyncShark.Desktop.ViewModels", StringComparison.Ordinal) &&
                   !target.StartsWith("Massdex.SyncShark.Desktop.Views", StringComparison.Ordinal) &&
                   !target.StartsWith("Massdex.SyncShark.Desktop.Services", StringComparison.Ordinal) &&
                   !target.StartsWith("Massdex.SyncShark.Desktop.Presentation", StringComparison.Ordinal) &&
                   !target.StartsWith("Massdex.SyncShark.Desktop.Text", StringComparison.Ordinal);
        }

        if (source.StartsWith("Massdex.SyncShark.Desktop.Services", StringComparison.Ordinal))
        {
            return !target.StartsWith("Massdex.SyncShark.Desktop.Host.Fake", StringComparison.Ordinal);
        }

        if (source.StartsWith("Massdex.SyncShark.Desktop.ViewModels", StringComparison.Ordinal))
        {
            return !target.StartsWith("Massdex.SyncShark.Desktop.Views", StringComparison.Ordinal) &&
                   !target.StartsWith("Massdex.SyncShark.Desktop.Host.Fake", StringComparison.Ordinal);
        }

        if (source.StartsWith("Massdex.SyncShark.Desktop.Presentation", StringComparison.Ordinal))
        {
            return !target.StartsWith("Massdex.SyncShark.Desktop.ViewModels", StringComparison.Ordinal) &&
                   !target.StartsWith("Massdex.SyncShark.Desktop.Views", StringComparison.Ordinal);
        }

        return true;
    }

    private static string NamespaceOf(Type type)
    {
        return type.Namespace ?? string.Empty;
    }

    private static IEnumerable<Type> Dependencies(Type type)
    {
        var seen = new HashSet<Type>();
        void Add(Type? candidate)
        {
            if (candidate is null || !seen.Add(candidate))
            {
                return;
            }

            if (candidate.IsArray)
            {
                Add(candidate.GetElementType());
                return;
            }

            if (candidate.IsGenericType)
            {
                foreach (var argument in candidate.GetGenericArguments())
                {
                    Add(argument);
                }
            }

            if (candidate.IsByRef || candidate.IsPointer)
            {
                Add(candidate.GetElementType());
            }
        }

        Add(type.BaseType);
        foreach (var contract in type.GetInterfaces())
        {
            Add(contract);
        }

        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic |
                                             BindingFlags.Instance | BindingFlags.Static |
                                             BindingFlags.DeclaredOnly))
        {
            Add(field.FieldType);
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic |
                                                    BindingFlags.Instance | BindingFlags.Static |
                                                    BindingFlags.DeclaredOnly))
        {
            Add(property.PropertyType);
        }

        foreach (var member in Methods(type))
        {
            if (member is MethodInfo method) Add(method.ReturnType);
            foreach (var parameter in member.GetParameters()) Add(parameter.ParameterType);
            foreach (var dependency in MethodBodyDependencies(member)) Add(dependency);
        }

        return seen;
    }

    private static IEnumerable<Type> MethodBodyDependencies(MethodBase method)
    {
        foreach (var (opCode, il, operandStart) in Instructions(method))
        {
            if ((opCode.OperandType is OperandType.InlineMethod or OperandType.InlineField or
                 OperandType.InlineType or OperandType.InlineTok) &&
                operandStart + 4 <= il.Length)
            {
                var token = BitConverter.ToInt32(il, operandStart);
                object? resolved = null;
                try
                {
                    resolved = opCode.OperandType == OperandType.InlineType
                        ? method.Module.ResolveType(token, method.DeclaringType?.GetGenericArguments(),
                            method.IsGenericMethod ? method.GetGenericArguments() : null)
                        : method.Module.ResolveMember(token, method.DeclaringType?.GetGenericArguments(),
                            method.IsGenericMethod ? method.GetGenericArguments() : null);
                }
                catch (ArgumentException)
                {
                    // A malformed token is not an operation reference.
                }

                if (resolved is Type resolvedType)
                {
                    yield return resolvedType;
                }
                else if (resolved is MemberInfo member && member.DeclaringType is { } declaring)
                {
                    yield return declaring;
                    if (member is FieldInfo field) yield return field.FieldType;
                    if (member is MethodBase call)
                    {
                        foreach (var parameter in call.GetParameters()) yield return parameter.ParameterType;
                        if (call is MethodInfo info)
                        {
                            yield return info.ReturnType;
                            foreach (var argument in info.GetGenericArguments()) yield return argument;
                        }
                    }
                }
            }

        }
    }

    private static IEnumerable<(OpCode Code, byte[] Il, int Operand)> Instructions(MethodBase method)
    {
        MethodBody? body;
        try
        {
            body = method.GetMethodBody();
        }
        catch (InvalidOperationException)
        {
            yield break;
        }

        var il = body?.GetILAsByteArray();
        if (il is null)
        {
            yield break;
        }

        var index = 0;
        while (index >= 0 && index < il.Length)
        {
            short code;
            if (il[index] == 0xFE)
            {
                if (index + 1 >= il.Length)
                {
                    yield break;
                }

                code = (short)(0xFE00 | il[index + 1]);
                index += 2;
            }
            else
            {
                code = il[index];
                index++;
            }

            if (!OpCodeMap.TryGetValue(code, out var opCode))
            {
                yield break;
            }

            var operandStart = index;
            yield return (opCode, il, operandStart);
            var step = OperandSize(opCode, il, operandStart);
            if (step < 0 || step > il.Length - index)
            {
                yield break;
            }

            index += step;
        }
    }

    private static IEnumerable<(string Owner, string Value)> StringLiterals(Assembly assembly)
    {
        foreach (var type in assembly.GetTypes())
        {
            if (type == typeof(global::SyncShark.Dropbox.DropboxProtocol) || type.DeclaringType == typeof(global::SyncShark.Dropbox.DropboxProtocol)) continue;
            // The linked updater still emits Desktop diagnostics; the wire protocol does not.
            if (type.Namespace is "SyncShark.Cli.Shared" or "SyncShark.Cli.Shared.Api" &&
                (type.DeclaringType ?? type) != typeof(global::SyncShark.Cli.Shared.ReleaseUpdates) &&
                (type.DeclaringType ?? type) != typeof(global::SyncShark.Cli.Shared.ReleaseMetadata)) continue;
            if (type.FullName is "Massdex.SyncShark.Desktop.Host.Fake.FakeHostSamples" or
                "Massdex.SyncShark.Desktop.Host.Fake.FakeHostText")
            {
                continue;
            }

            foreach (var method in Methods(type))
            {
                if (type == typeof(ExplorerHandlers) && method.Name == ".cctor") continue; // Generated from the UI command catalog.
                if (method.Name is "PrintMembers" or "InitializeComponent" ||
                    (type == typeof(Massdex.SyncShark.Desktop.Presentation.CommandGlyph) && method.Name == "GeometryFor"))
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

    private static IEnumerable<MethodBase> Methods(Type type)
    {
        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                                               BindingFlags.Instance | BindingFlags.Static |
                                               BindingFlags.DeclaredOnly))
        {
            yield return method;
        }

        foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic |
                                                         BindingFlags.Instance | BindingFlags.Static |
                                                         BindingFlags.DeclaredOnly))
        {
            yield return constructor;
        }
    }

    private static IEnumerable<string> MethodLiterals(MethodBase method)
    {
        foreach (var (opCode, il, operandStart) in Instructions(method))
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

    private static int OperandSize(OpCode opCode, byte[] il, int operandStart)
    {
        return opCode.OperandType switch
        {
            OperandType.InlineNone => 0,
            OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
            OperandType.InlineVar => 2,
            OperandType.InlineI or OperandType.InlineBrTarget or OperandType.InlineField or
                OperandType.InlineMethod or OperandType.InlineType or OperandType.InlineTok or
                OperandType.InlineString or OperandType.InlineSig or OperandType.ShortInlineR => 4,
            OperandType.InlineI8 or OperandType.InlineR => 8,
            OperandType.InlineSwitch => SwitchSize(il, operandStart),
            _ => 0,
        };
    }

    private static int SwitchSize(byte[] il, int operandStart)
    {
        if (operandStart + 4 > il.Length)
        {
            return 4;
        }

        var count = BitConverter.ToInt32(il, operandStart);
        var remaining = il.Length - operandStart - 4;
        if (count < 0 || count > remaining / 4)
        {
            return 4;
        }

        return 4 + (4 * count);
    }
}
