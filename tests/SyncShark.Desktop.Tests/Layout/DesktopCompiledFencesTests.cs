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
    // Words that are protocol values, binding tags, glyph keys or OS syntax, pinned to the type that uses them:
    // the same word elsewhere is checked like any other literal.
    private static readonly Dictionary<string, HashSet<string>> NonUiSites = new(StringComparer.Ordinal)
    {
        ["Massdex.SyncShark.Desktop.ViewModels.Settings.DriveSettings"] = ["probe", "install", "https://github.com/winfsp/winfsp"],
        ["Massdex.SyncShark.Desktop.App"] = ["--scenario", "--scenario=", "--tray"],
        ["Massdex.SyncShark.Desktop.ExplorerRequest"] = [" { ", "--explorer"],
        ["Massdex.SyncShark.Desktop.Host.Contracts.HostStartResult"] = [" { "],
                ["Massdex.SyncShark.Desktop.Host.Contracts.StatusRead"] = [" { ", "unavailable"],
        ["Massdex.SyncShark.Desktop.Host.Fake.FakeHostClient"] = ["Automatic", "InProgress", "Requested", "pair-design", "run-design-live-autosync", "run-design-live-repair"],
        ["Massdex.SyncShark.Desktop.Host.Fake.FakeHostSample"] = [" { "],
        ["Massdex.SyncShark.Desktop.Host.Fake.FakeHostState"] = ["notReady", "notRunning", "notTrusted", "unavailable", "unsupported"],
        ["Massdex.SyncShark.Desktop.Host.Fake.FakeHostScenarios"] = ["--scenario", "--scenario="],
        ["Massdex.SyncShark.Desktop.Host.Fake.FakeRunService"] = [":0", "Ended", "InProgress", "absent", "invalid", "missing", "ok", "refused"],
        ["Massdex.SyncShark.Desktop.Host.Fake.FakeStatusReader"] = ["fake-host", "ok", "refused"],
        ["Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost"] = ["Acting", "Idle", "N", "absent", "both", "copyToDropbox", "copyToPc", "dropbox", "invalid", "local", "match", "none", "notKnown", "notRunning", "off", "ok", "on", "pc", "refused", "remote", "removeDropbox", "removePc", "stopSync", "syncAgain", "synced", "unknown", "unsupported", "character", "keep"],
        ["Massdex.SyncShark.Desktop.Host.IHostClient"] = ["unsupported"],
        ["Massdex.SyncShark.Desktop.Host.IStructuredHost"] = ["unsupported"],
        ["Massdex.SyncShark.Desktop.Host.LiveHost"] = ["--notify-ready", ".", "1", ":", "Sync Shark.exe", "invalid", "malformed", "missing", "notReady", "notRunning", "notTrusted", "ok", "unavailable", "unsupported"],
        ["Massdex.SyncShark.Desktop.Presentation.CommandGlyph"] = ["DropboxIconTemplate", "dropbox"],
        ["Massdex.SyncShark.Desktop.Presentation.WorkspaceMenuItem"] = ["history", "pause"],
        ["Massdex.SyncShark.Desktop.Services.ConfirmRequest"] = [" { "],
        ["Massdex.SyncShark.Desktop.Services.DropboxFolderLink"] = ["?preview="],
        ["Massdex.SyncShark.Desktop.Services.InstanceName"] = [".", ".Activate", ".SingleInstance", "SyncSharkDesktop", "SyncSharkDesktop.", "unknown"],
        ["Massdex.SyncShark.Desktop.Services.PreferencePaths"] = ["SyncSharkDesktop", "status-icons.txt", "theme.txt"],
        ["Massdex.SyncShark.Desktop.Services.ReleaseUpdate"] = [" { "],
        ["Massdex.SyncShark.Desktop.Services.ReleaseUpdates"] = ["\r\n", "\"", "*.complete", "-", ".", ".complete", ".exe", "CommandLine", "ConnectServer", "Create", "CreateFlags", "CurrentDirectory", "ExecMethod_", "F1B32785-6FBA-4FCF-9D55-7B8E7F157091", "Get", "InParameters", "Methods_", "N", "ProcessId", "ProcessStartupInformation", "ReturnValue", "SHA256SUMS", "SpawnInstance_", "SyncShark-Desktop", "SyncShark-Setup-v", "WbemScripting.SWbemLocator", "Win32_Process", "Win32_ProcessStartup", "arm64", "assets", "body", "browser_download_url", "download.lock", "massdex/sync-shark-releases", "prerelease", "tag_name", "x64"],
        ["SyncShark.Host.Presentation.GlyphPaths"] = [" { ", "category", "delete", "download", "height", "width"],
        ["SyncShark.Host.Presentation.NewFolderEdit"] = [" { "],
        ["SetupFileSystem"] = ["-", ":", "X8", "object.invalid"],
        ["Massdex.SyncShark.SetupMessages"] = ["']", "message[@key='", "setup-strings.xml"],
        ["Massdex.SyncShark.Desktop.Services.SingleInstance"] = [".", "null"],
        ["Massdex.SyncShark.Desktop.Services.ThemeService"] = [".new", "AppsUseLightTheme"],
        ["Massdex.SyncShark.Desktop.Services.TrayController"] = ["close", "folder", "sync"],
        ["Massdex.SyncShark.Desktop.Services.TrayIconFactory"] = ["StatusMark"],
        ["Massdex.SyncShark.Desktop.Services.WpfExternalActions"] = [" --tray", "\"", "Sync Shark Desktop.exe", "explorer.exe", "/select,"],
        ["Massdex.SyncShark.Desktop.ViewModels.Connections.ConnectionsViewModel"] = [" { ", "dropbox", "ok"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesRow"] = ["file", "folder", "g", "delete"],
        ["Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel"] = [" { ", "absent", "copy", "edit", "delete", "file", "pdf", "video", "ok", "invalid", "notReady", "unsupported"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.DropboxFolderBrowser"] = ["remote"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FirstSyncOption"] = [" { "],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderChangeRow"] = [" { ", "both", "dropbox", "pc", "synced"],
        ["Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel"] = [" { ", ".", "..", "app", "delete", "download", "first-sync", "keep", "local", "malformed", "now", "off", "on", "remote", "sync"],
        ["Massdex.SyncShark.Desktop.ViewModels.FreshnessGate"] = ["malformed", "ok", "unavailable"],
        ["Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel"] = ["FileChanges", "unavailable"],
        ["Massdex.SyncShark.Desktop.ViewModels.HostConnectionStateMapper"] = ["notRunning", "notTrusted", "refused", "unsupported"],
        ["Massdex.SyncShark.Desktop.ViewModels.HostOutcomeText"] = [": ", "ok", "unknown"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticeActionDisplay"] = [" { ", "Paste", "brokenSync", "cloud", "delete", "edit", "folder", "pause", "play", "sync"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticeRow"] = [" { ", ": ", "G"],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticeTarget"] = [" { "],
        ["Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel"] = [" { ", "both", "dropbox", "notReady", "notRunning", "notTrusted", "unavailable", "unsupported"],
        ["Massdex.SyncShark.Desktop.ViewModels.Runs.PairOption"] = [" { "],
        ["Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel"] = [" { ", "G", "copy"],
        ["Massdex.SyncShark.Desktop.ViewModels.Runs.RunsViewModel"] = [" \u2013 ", ": ", "FileChanges", "Retention", "ThirtyDays"],
        ["Massdex.SyncShark.Desktop.ViewModels.ShellViewModel"] = ["activity", "folder", "unavailable", "unknown"],
        ["Massdex.SyncShark.Desktop.ViewModels.Tray.TrayPairItem"] = [" (", ")"],
        ["Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel"] = ["FileChanges", "Idle", "malformed", "pause", "play"],
        ["Massdex.SyncShark.Desktop.Views.Dialogs.ConfirmWindow"] = ["DangerIconButton"],
        ["Massdex.SyncShark.Desktop.Views.Files.FilesView"] = ["folder"],
        ["Massdex.SyncShark.Desktop.Views.FolderPairs.PairHeaderConverter"] = ["computer", "dropbox"],
        ["Massdex.SyncShark.Desktop.Views.FolderPairs.PairsView"] = ["duplicate"],
        ["Massdex.SyncShark.Desktop.Views.Home.HomeView"] = ["RoomyActivityRowHeight"],
        ["SyncShark.Cli.Shared.Api.PauseChoice"] = ["half-hour", "indefinite", "tomorrow"],
        ["SyncShark.Host.Presentation.ActivityFilter"] = ["FileChanges", "SevenDays", "ThirtyDays"],
        ["SyncShark.Host.Presentation.ActivityHistory`1"] = ["FileChanges"],
        ["SyncShark.Host.Presentation.ActivityMatch"] = ["computer", "delete", "download", "edit", "folder"],
        ["SyncShark.Host.Presentation.ClientText"] = ["0.#"],
        ["SyncShark.Host.Presentation.FirstSyncChoice"] = ["dropbox", "keep", "match", "newest", "pc", "respect"],
        ["SyncShark.Host.Presentation.FolderChangeBatch"] = ["both", "malformed", "synced"],
        ["SyncShark.Host.Presentation.FolderChangeText"] = ["both", "copyToDropbox", "copyToPc", "dropbox", "lastKnown", "malformed", "none", "notKnown", "pc", "refused", "removeDropbox", "removePc", "stopSync", "syncAgain", "synced"],
        ["SyncShark.Host.Presentation.FolderDraft"] = ["both", "dropbox", "local", "pc", "synced"],
        ["SyncShark.Host.Presentation.FolderListings"] = [":", "local:", "remote:", "synced"],
        ["SyncShark.Host.Presentation.FolderSelection"] = ["both", "synced"],
        ["SyncShark.Host.Presentation.HomeActivityCard"] = [" { "],
        ["SyncShark.Host.Presentation.NoticeFilter"] = ["FailNameForbidden", "NoticeShort", "character"],
        ["SyncShark.Host.Presentation.NoticePreview"] = ["unrepresentable"],
        ["SyncShark.Host.Presentation.PairStateMapper"] = ["DiskFull", "Idle", "check", "pause", "sync"],
        ["SyncShark.Host.Presentation.RenameCheck"] = ["endsWithDot", "endsWithSpace", "reservedName"],
        ["SyncShark.Host.Presentation.RunLine"] = [" { "],
        ["SyncShark.Host.Presentation.RunLineText"] = [": ", "Requested", "ddd d MMM yyyy HH:mm", "file", "folder"],
        ["XamlGeneratedNamespace.GeneratedInternalTypeHelper"] = ["_CreateDelegate"],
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
            foreach (Match key in Regex.Matches(File.ReadAllText(file), @"\{\w+:Text\s+Key=(\w+)\}")) used.Add(key.Groups[1].Value);
        var generator = File.ReadAllText(Path.Combine(app, "..", "..", "ExplorerMenu", "Generate-ExplorerMenu.ps1"));
        foreach (Match key in Regex.Matches(generator, @"\$text\.(\w+)")) used.Add(key.Groups[1].Value);
        // Shared presentation, the Desktop name client wording and the Android client (the catalog's other reader) through the typed
        // ClientKey, which compiles to a number, so read their source.
        foreach (var file in Directory.EnumerateFiles(Path.Combine(app, "..", "..", "core", "SyncShark.Host", "Presentation"), "*.cs")
            .Concat(Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories).Where(AuthoredSource))
            .Concat(Directory.EnumerateFiles(Path.Combine(app, "..", "SyncShark.Android"), "*.cs", SearchOption.AllDirectories).Where(AuthoredSource)))
            used.UnionWith(TypedClientKeys(File.ReadAllText(file)));
        // ActionText prefixes operation names; the settings and ignore-rule views look up enum names directly.
        used.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.Op>().Select(op => "Effect" + op));
        foreach (var entry in Text.DesktopTextTests.AuditedOperations)
            used.Add((entry[2] is "Failed" ? "Failed" : (string)entry[0]) + (string)entry[1]);
        used.UnionWith(global::SyncShark.Cli.Shared.Api.PauseChoice.All.Select(choice => choice.TextKey));
        used.UnionWith(Enum.GetNames<global::Massdex.SyncShark.Desktop.Services.StatusIconStyle>());
        used.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.RenameOutcome>().Select(outcome => "Rename" + outcome));
        used.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.IgnoreRule.KindName>());
        // The Notices filter's short reason labels: one per notice reason, which the host names by its text key.
        used.UnionWith(Enum.GetNames<global::SyncShark.Core.Contracts.TextKey>().Select(reason => "NoticeShort" + reason));
        used.UnionWith(Enum.GetNames<global::SyncShark.Host.Presentation.FileGroup>().Select(group => nameof(global::SyncShark.Host.Presentation.FileGroup) + group));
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

    private static string[] Offenders(IEnumerable<(string Type, string Owner, string Value)> literals)
    {
        var protocolValues = typeof(global::SyncShark.Dropbox.DropboxProtocol).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).ToHashSet(StringComparer.Ordinal);
        return literals
            .Where(item => !(NonUiSites.TryGetValue(item.Type, out var words) && words.Contains(item.Value)))
            .Where(item => !(item.Owner == typeof(global::SyncShark.Host.Presentation.FileTypes).FullName + ".FromExtension" && Regex.IsMatch(item.Value, @"^\.[a-z0-9]+$")))
            .Where(item => IsUserVisible(item.Value) && !(item.Owner == typeof(RunEventText).FullName + "." + nameof(RunEventText.ActionText) &&
                protocolValues.Contains(item.Value)))
            .Select(item => item.Owner + ": " + item.Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    [Fact]
    public void A_pinned_word_is_allowed_only_in_its_own_type()
    {
        var (type, word) = (typeof(PairStateMapper).FullName!, "pause");
        Assert.Empty(Offenders([(type, type + ".Pinned", word)]));
        Assert.Single(Offenders([(typeof(DesktopText).FullName!, typeof(DesktopText).FullName + ".Elsewhere", word)]));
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
                if (!IsAllowedDependency(source,target) && !IsVerifiedLaunchDependency(type,dependency))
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
        Assert.True(IsVerifiedLaunchDependency(typeof(global::SyncShark.Cli.Shared.DriveProgram),typeof(global::SyncShark.Core.Act.SelectedFiles)));
        Assert.False(IsVerifiedLaunchDependency(typeof(PairsViewModel),typeof(global::SyncShark.Core.Act.SelectedFiles)));
        Assert.False(IsVerifiedLaunchDependency(typeof(global::SyncShark.Cli.Shared.DriveProgram),typeof(global::SyncShark.Core.Act.DriveImages)));
    }

    [Fact]
    public void A_method_body_only_operation_reference_is_seen()
    {
        Assert.Contains(typeof(BodyTarget), Dependencies(typeof(BodyCaller)));
    }

    private static class BodyTarget
    {
        internal static void Touch()
        {
        }
    }

    private static class BodyCaller
    {
        internal static void Call()
        {
            BodyTarget.Touch();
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

    // The common signed launcher holds the executable and its ancestors through launch. CoreLayoutChecks
    // also fences the individual OpenFile and DirectoryChain constructor calls in this exact source.
    private static bool IsVerifiedLaunchDependency(Type source,Type target) =>
        source==typeof(global::SyncShark.Cli.Shared.DriveProgram) &&
        (target==typeof(global::SyncShark.Core.Act.SelectedFiles) || target==typeof(global::SyncShark.Core.Act.SelectedFiles.DirectoryChain));

    private static bool IsAllowedDependency(string source, string target)
    {
        // MODULES.md: Desktop uses SyncShark.Core for contract types only, never its engine or store.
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

    private static IEnumerable<(string Type, string Owner, string Value)> StringLiterals(Assembly assembly)
    {
        foreach (var type in assembly.GetTypes())
        {
            var outer = type;
            while (outer.DeclaringType is { } declaring) outer = declaring;
            if (type == typeof(global::SyncShark.Dropbox.DropboxProtocol) || type.DeclaringType == typeof(global::SyncShark.Dropbox.DropboxProtocol) || type.Namespace is "SyncShark.Cli.Shared" or "SyncShark.Cli.Shared.Api") continue; // Linked protocol code is not Desktop UI text.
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

                foreach (var value in MethodLiterals(method))
                {
                    yield return (outer.FullName!, type.FullName + "." + method.Name, value);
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
