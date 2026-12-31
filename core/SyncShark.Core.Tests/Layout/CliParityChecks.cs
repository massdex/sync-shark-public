extern alias cli;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using cli::SyncShark.Cli.Shared;
using cli::SyncShark.Cli.Shared.Api;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Checks every published command against its help and its capability row, that it sends its action, and what it refuses.</summary>
public static class CliParityChecks
{
    public static async Task Run()
    {
        var document = await File.ReadAllLinesAsync(CoreLayoutChecks.Arguments.Inventory);
        using var stream = typeof(Text).Assembly.GetManifestResourceStream(ResourceNames.Cli) ?? throw new InvalidDataException(ResourceNames.Cli);
        using var catalog = JsonDocument.Parse(stream);
        Published(catalog.RootElement, document);
        await Routing(catalog.RootElement);
        await AccountRequests();
        Refusals();
        Values(catalog.RootElement);
        StartWithWindows();
    }

    // The catalog, the help and the capability document say the same.
    private static void Published(JsonElement catalog, string[] document)
    {
        var rows = catalog.GetProperty("commands").EnumerateArray().Select(x =>
            (Name: x.GetProperty("command").GetString()!, Usage: x.GetProperty("usage").GetString()!, Effect: x.GetProperty("effect").GetString()!)).ToArray();
        Check.Require(rows.Length > 0 && rows.Select(x => x.Name).Distinct().Count() == rows.Length, "Empty or duplicate command registry");
        foreach (var row in rows)
            Check.Require(document.Count(line => line == $"| `{row.Name}` | `{row.Usage.Replace("|", "\\|")}` | {row.Effect} |") == 1, row.Name);
        var help = CliSyntax.Help().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var row in rows) Check.Require(help.Contains(row.Usage, StringComparer.Ordinal), row.Usage);
    }

    private static async Task AccountRequests()
    {
        Check.Require(CliSyntax.Parse(["accounts", "list"]) is {} accounts && CliSyntax.IsRead(accounts.CommandKey) &&
            CliSyntax.Parse(["accounts", "list", "--account", "a"]) == null && await Sends(accounts, "account.list"),
            "Expected a single read of every connected account, even without profile details");
        var google = global::SyncShark.Dropbox.Connections.GoogleService;
        var id = global::SyncShark.Dropbox.Connections.CreateGoogleId("fixture-one");
        const string file = @"C:\Parent\client.json";
        Check.Require(CliSyntax.GoogleService == google && CliSyntax.Parse(["accounts", "connect", "--service", "other"]) == null,
            "service vocabulary differs");
        foreach (var (args, expected) in new (string[], ConnectAccount)[] {
            ([], new()), (["--service", "dropbox"], new("dropbox")),
            (["--service", google, "--client-file", file], new(google, file)),
            (["--service", google, "--account", id], new(google, Account: id)) })
        {
            var parsed = CliSyntax.Parse(["accounts", "connect", ..args])!;
            Check.Require(cli::SyncShark.Cli.CliRequest.Of(parsed, null).Equals(expected) && await Sends(parsed, "account.connect"),
                "account request or reply changed");
        }
        Check.Require(JsonSerializer.Serialize(new ConnectAccount(), ApiWire.Json) == "{}" &&
            JsonSerializer.Serialize(new FolderChildren(null, null, ""), ApiWire.Json) == "{\"path\":\"\"}" &&
            JsonSerializer.Serialize(new FolderCursor(null), ApiWire.Json) == "{}", "legacy request or cursor changed");
        Check.Require(JsonSerializer.SerializeToElement(new FolderChildren(null,null,"",ParentId:""),ApiWire.Json).GetProperty("parentId").GetString() == "" &&
            JsonSerializer.Serialize(new FolderCursor(null,null,id),ApiWire.Json) == $"{{\"parentId\":\"{id}\"}}" &&
            JsonSerializer.SerializeToElement(new FolderCursor(null,null,id,"Plans"),ApiWire.Json).GetProperty("parentName").GetString() == "Plans",
            "root, resolved folder ID or its name was dropped, or a reply without a name changed");
    }

    // Each command sends its own action's method, a preview only when it asks for one.
    private static async Task Routing(JsonElement catalog)
    {
        Check.Require(CliSyntax.Parse(["settings", "ignores"]) is { IsPreview: true } &&
            CliSyntax.Parse(["settings", "ignores", "--rules", "none"]) is { IsPreview: false } &&
            CliSyntax.Parse(["ignores", "set", "--rules", "none"]) == null, "A read or missing pair could replace the global list");
        string[] api = ["dropbox","api","--account","a","--route","files/delete_v2"];
        Check.Require(CliSyntax.Parse(api) is { IsPreview:true } dry && await Sends(dry,"dropbox.api") &&
            CliSyntax.Parse([..api,"--confirm"]) is { IsPreview:false } send && await Sends(send,"dropbox.api") &&
            CliSyntax.Parse(["dropbox","routes","--search","files"]) is {} list && CliSyntax.IsRead(list.CommandKey) && await Sends(list,"dropbox.routes") &&
            CliCatalogResource.ChangingMethods(catalog).Contains("dropbox.api"),"Dropbox action, preview or route listing was misrouted");
        Check.Require(CliSyntax.Parse(["activity","--pair","p","--account","a","--search","hit"]) is {} activity &&
            CliSyntax.IsRead(activity.CommandKey) && CliSyntax.Method(activity.CommandKey) == "activity.page" &&
            CliSyntax.Parse(["activity","--confirm"]) == null && await Sends(activity,"activity.page"),"Activity was not a single host read");
        Check.Require(CliSyntax.Parse(["devices","list","--account","a"]) is {} devices && CliSyntax.IsRead(devices.CommandKey) && await Sends(devices,"device.list"),
            "The list of devices was misrouted, or a partial one was not shown");
        Check.Require(CliSyntax.Parse(["activity","--pair","p","--account","a","--search","hit","--device","d"]) is {} other && await Sends(other,"activity.page"),
            "Another device was not asked first, or its page was not read");
        Check.Require(CliSyntax.Parse(["activity","--device","d"]) is {} unnamed && !await Sends(unnamed,"activity.page"), "A device without its account was read");
        Check.Require(CliSyntax.Parse(["bin","empty"]) is {} preview && !preview.Flag(OptionKeys.Confirm) &&
            CliSyntax.Parse(["bin","empty","--confirm"]) is {} confirm && confirm.Flag(OptionKeys.Confirm) &&
            CliSyntax.Method(confirm.CommandKey) == "bin.empty", "Bin confirmation must be explicit");
        Check.Require(CliSyntax.Parse(["update"]) is { CommandKey: CommandKeys.Update, IsPreview: true } &&
            CliSyntax.Parse(["update", "--confirm"]) is { CommandKey: CommandKeys.Update, IsPreview: false } &&
            !CliCatalogResource.Methods(catalog).ContainsKey(CommandKeys.Update), "Update must be local and require explicit confirmation");
        Check.Require(CliSyntax.Parse(["drives","install"])==null,"Drive support must not require a separate install command");
        // Each of those commands, run through the CLI, sends its action's method; an alias moved to another command is caught.
        var unrouted = await Unrouted(catalog);
        Check.Require(unrouted == null, unrouted ?? "");
        foreach (var (key, alias) in new[] { ("ItemRename", CommandKeys.Logs), ("PairSetPaused", CommandKeys.Retry) })
        {
            var wrong = JsonNode.Parse(catalog.GetRawText())!;
            wrong["operations"]!.AsArray().Single(o => o!["key"]!.GetValue<string>() == key)!["cli"] = new JsonArray(alias);
            using var mutated = JsonDocument.Parse(wrong.ToJsonString());
            Check.Require(await Unrouted(mutated.RootElement) != null, $"The routing check passed {key} pointed at {alias}");
        }
        var relabelled = JsonNode.Parse(catalog.GetRawText())!;
        var rename = relabelled["operations"]!.AsArray().Single(o => o!["key"]!.GetValue<string>() == "ItemRename")!;
        rename["kind"] = "read";
        rename["cli"] = new JsonArray();
        using var readOnly = JsonDocument.Parse(relabelled.ToJsonString());
        Check.Require(await Unrouted(readOnly.RootElement) != null, "Rename passed as a client-only read");
    }

    // A command without its target, choice or name is refused.
    private static void Refusals()
    {
        foreach (var verb in new[] { "mute", "restore", "exclude", "delete", "rename", "use-this-version" })
            Check.Require(CliSyntax.Parse(["notices", verb, "--pair", "p"]) == null,
                $"Notice {verb} accepted an unspecified path");
        Check.Require(CliSyntax.Parse(["notices", "delete", "--pair", "p", "--rel", "x"]) == null,
            "Permanent delete accepted no refusal version");
        foreach (var verb in new[] { "retry", "ignore" })
            Check.Require(CliSyntax.Parse([verb, "--pair", "p", "--rel", "x"]) != null &&
                CliSyntax.Parse(["notices", verb, "--pair", "p", "--rel", "x"]) == null, verb);
        foreach (var verb in new[] { "exclude", "include" })
            Check.Require(CliSyntax.Parse(["pairs", verb, "--pair", "p"], out var error) == null &&
                error == $"pairs {verb} requires --rel <path>.", verb);
        foreach (var verb in new[] { "make online-only", "keep on this pc" }) {
            var words = verb.Split(' ');
            Check.Require(CliSyntax.Parse([..words, "--pair", "p", "--rel", "folder/file"]) != null &&
                CliSyntax.Parse([..words, "--pair", "p"]) == null, verb);
        }
        Check.Require(CliSyntax.Parse(["pairs", "rename", "--pair", "p"]) == null &&
            CliSyntax.Parse(["pairs", "rename", "--name", "New name"]) == null, "Rename requires both ID and name");
        foreach (var choice in new[] { "sync-shark", "dropbox" })
            Check.Require(CliSyntax.Parse(["pairs", "explorer-icon", "--pair", "p", "--choice", choice]) != null, choice);
        foreach (var choice in new[] { "cancel", "download", "now" })
            Check.Require(CliSyntax.Parse(["pairs", "remove", "--pair", "p", "--choice", choice]) != null, choice);
        Check.Require(CliSyntax.Parse(["pairs", "remove", "--pair", "p"]) != null &&
            CliSyntax.Parse(["pairs", "new-files", "--pair", "p"]) == null, "Remove offers choices; new-files requires one");
        Check.Require(CliSyntax.Parse(["pairs","account","--pair","p","--account","a","--path","/New","--local",@"C:\Folder"])!=null,"Endpoint change accepts the local root");
        string[] create = ["folders", "create", "--account", "a", "--path", "/"];
        Check.Require(CliSyntax.Parse([..create,"--name","Child"]) != null &&
            CliSyntax.Parse(create) == null && new[]{"..","a/b",@"a\b"}.All(name =>
                CliSyntax.Parse([..create,"--name",name]) == null), "Folder creation needs one child name");
    }

    // What an option accepts.
    private static void Values(JsonElement catalog)
    {
        // Each command is offered every command's choices and an unknown word; it takes only its own.
        var choices = catalog.GetProperty("commands").EnumerateArray().SelectMany(ChoicesOf).Append(Sample).Distinct().ToArray();
        foreach (var command in catalog.GetProperty("commands").EnumerateArray().Where(c => c.GetProperty("options").EnumerateArray().Any(o => o.GetString() == OptionKeys.Choice)))
        {
            var usage = command.GetProperty("usage").GetString()!; var flag = "--choice ";
            var listed = usage[(usage.IndexOf(flag, StringComparison.Ordinal) + flag.Length)..].Split(' ', ']')[0].Split('|');
            string[] words = [.. command.GetProperty("command").GetString()!.Split(' '), .. (usage.Contains("--pair") ? new[] { "--pair", "p" } : [])];
            Check.Require(choices.Where(choice => CliSyntax.Parse([.. words, "--choice", choice]) is { } sent && OptionKeys.AcceptsChoice(sent)).ToHashSet().SetEquals(listed), usage);
        }
        foreach (var rules in new[] { "1:x", "99:x", "-1:x", "filename,foldername:x", "FileName,FileName:x" })
        {
            string? refused = null;
            try { IgnoreRule.ParseForEdit(rules); } catch (InvalidDataException e) { refused = e.Message; }
            Check.Require(refused != null, $"--rules read {rules} as another kind of rule");
        }
        Check.Require(IgnoreRule.ParseForEdit("file-name:a;FOLDERNAME :b").SequenceEqual([new(IgnoreRule.KindName.FileName, "a"), new(IgnoreRule.KindName.FolderName, "b")]),
            "--rules refused a kind's own name");
        Check.Require(Enumerable.Range(0, char.MaxValue + 1).Select(c => (char)c).Where(c => WindowsNames.IsWindowsPart(c.ToString())).ToHashSet()
            .SetEquals(Path.GetInvalidFileNameChars()), "--character does not take exactly the characters Windows refuses");
    }

    // The command sets exactly the entries it names, in a registry key of its own, never the one Windows reads, and asks no host.
    private static void StartWithWindows()
    {
        const string sync = "Sync Shark", tray = "Sync Shark Desktop", foreign = "other.exe";
        string Program(string name, string arguments = "") => $"\"{Path.Combine(AppContext.BaseDirectory, name)}.exe\"{arguments}";
        string syncOn = Program(sync), trayOn = Program(tray, " --tray"), refusal = Text.Get(TextKey.StartupEntryInUse) + Environment.NewLine;
        string[] words = ["settings", "start-with-windows"];
        foreach (var refused in new string[][] { [], ["--sync"], ["--sync", "yes"], ["--tray", "ON"], ["--choice", "on"] })
            Check.Require(CliSyntax.Parse([.. words, .. refused]) == null, "Start with Windows accepted: " + string.Join(' ', refused));
        var faults = new List<string>();
        // The options, what each entry holds before and after, and how the command ends.
        foreach (var (args, before, after, exit, said) in new (string Args, string?[] Before, string?[] After, int Exit, string Said)[] {
            ("--sync on", [null, null], [syncOn, null], 0, ""), ("--tray on", [null, null], [null, trayOn], 0, ""),
            ("--sync off", [syncOn, trayOn], [null, trayOn], 0, ""), ("--tray off", [syncOn, trayOn], [syncOn, null], 0, ""),
            ("--sync on --tray on", [null, null], [syncOn, trayOn], 0, ""), ("--tray on --sync off", [syncOn, null], [null, trayOn], 0, ""),
            ("--sync on", [foreign, trayOn], [foreign, trayOn], 1, refusal), ("--tray off", [syncOn, foreign], [syncOn, foreign], 1, refusal),
            ("--sync on --tray on", [foreign, null], [foreign, trayOn], 1, refusal) })
        {
            var runKey = @"Software\" + Guid.NewGuid();
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(runKey);
            try
            {
                foreach (var (name, value) in new[] { sync, tray }.Zip(before)) if (value != null) key.SetValue(name, value);
                using var error = new StringWriter();
                var ended = cli::SyncShark.Cli.StartupCommand.Run(CliSyntax.Parse([.. words, .. args.Split(' ')])!, runKey, error);
                var held = new[] { key.GetValue(sync) as string, key.GetValue(tray) as string };
                if (ended != exit || error.ToString() != said || !held.SequenceEqual(after))
                    faults.Add($"{args} on [{string.Join(", ", before)}]: exit {ended}, [{string.Join(", ", held)}], {error}");
            }
            finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(runKey); }
        }
        Check.Require(faults.Count == 0, string.Join(Environment.NewLine, faults));
    }

    // The first alias of an action whose command does not send the action's method, or null.
    private static async Task<string?> Unrouted(JsonElement root)
    {
        var options = root.GetProperty("options").EnumerateArray().ToDictionary(o => o.GetProperty("key").GetString()!);
        var commands = root.GetProperty("commands").EnumerateArray().GroupBy(c => c.GetProperty("key").GetString()!).ToDictionary(g => g.Key, g => g.First());
        var actions = commands.Keys.Where(k => !CliSyntax.IsRead(k) && k is not (CommandKeys.Logs or CommandKeys.DiagnosticsExport or CommandKeys.Update or CommandKeys.SetupApprove or CommandKeys.SettingsStartWithWindows or CommandKeys.HostStart)).ToHashSet();
        foreach (var op in root.GetProperty("operations").EnumerateArray().Where(o => CliCatalogResource.ChangesState(o.GetProperty("kind").GetString())))
        {
            if (op.GetProperty("cli").GetArrayLength() == 0) return "Action without a CLI command: " + op.GetProperty("method").GetString();
            foreach (var alias in op.GetProperty("cli").EnumerateArray().Select(a => a.GetString()!))
            {
                var method = op.GetProperty("method").GetString()!;
                if (!actions.Remove(alias) || Invocation(commands[alias], options) is not { } invocation || !await Sends(invocation, method))
                    return $"{alias} does not send {method}";
            }
        }
        return actions.FirstOrDefault();
    }

    private static string[] ChoicesOf(JsonElement command) =>
        command.TryGetProperty("choices", out var choices) ? choices.EnumerateArray().Select(v => v.GetString()!).ToArray() : [];

    // The command with every option it takes, each with a value the CLI accepts.
    private static CliInvocation? Invocation(JsonElement command, Dictionary<string, JsonElement> options)
    {
        string[] Candidates(JsonElement option) => option.GetProperty("key").GetString() switch {
            OptionKeys.Days or OptionKeys.Gigabytes => ["1"], OptionKeys.Rules => [NoRules], OptionKeys.Character => [Colon],
            _ => option.GetProperty("values").EnumerateArray().Select(v => v.GetString()!).DefaultIfEmpty(Sample).ToArray() };
        var args = new List<string>(command.GetProperty("command").GetString()!.Split(' ')); string[] choices = [];
        foreach (var option in command.GetProperty("options").EnumerateArray().Select(k => options[k.GetString()!]))
        {
            var flag = option.GetProperty("flag").GetString()!;
            if (!option.GetProperty("takesValue").GetBoolean()) args.Add(flag);
            else if (option.GetProperty("key").GetString() == OptionKeys.Choice) choices = ChoicesOf(command);
            else args.AddRange([flag, Candidates(option)[0]]);
        }
        var choiceFlag = options[OptionKeys.Choice].GetProperty("flag").GetString()!;
        return (choices.Length == 0 ? [(string?)null] : choices.Cast<string?>()).Select(c => CliSyntax.Parse(c == null ? [.. args] : [.. args, choiceFlag, c]))
            .FirstOrDefault(i => i != null && OptionKeys.AcceptsChoice(i));
    }

    private const string Sample = "x", NoRules = "none", Colon = ":";

    // Notice renames and exclusions must send the preview and its confirmation, not just reach their method.
    private static async Task<bool> Sends(CliInvocation invocation, string method)
    {
        var previews = new List<bool>();
        using var output = new StringWriter();
        using var error = new StringWriter();
        (int? ExitCode, bool ReceivedExit) exit = await Host.CliAnswerChecks.Served(async server => {
            while (true) {
                var call = JsonSerializer.Deserialize<ApiCall>((await PipeFrame.ReadAsync(server, default)).AsSpan(1), ApiExchange.Reply)!;
                if (invocation.CommandKey == CommandKeys.Activity && call.Method == method)
                    await PipeFrame.WriteAsync(server,ApiWire.Frame(PipeFrame.Output,DateTime.UnixEpoch),default);
                await PipeFrame.WriteAsync(server, ApiWire.ResultFrame(Reply(invocation, method, call, previews)), default);
            }
        }, client => new cli::SyncShark.Cli.CliExchange(client,invocation,output,error,default).Run());
        if (method == "account.list")
            return previews is [false] && exit.ExitCode == CliSyntax.SuccessExitCode &&
                JsonSerializer.Deserialize<AccountInfo[]>(output.ToString(), ApiWire.Json) is [{ Id: "a" }, { Id: "b", Verified: false }];
        if (invocation.CommandKey == CommandKeys.AccountsConnect)
            return previews is [false] && exit.ExitCode == CliSyntax.SuccessExitCode && output.ToString().Trim() == Sample;
        if (invocation.CommandKey == CommandKeys.DropboxApi)
            return previews.SequenceEqual([invocation.IsPreview]) && exit.ExitCode == CliSyntax.TransientExitCode && output.ToString().Length == 0 &&
                JsonDocument.Parse(error.ToString()).RootElement.GetProperty("error").GetProperty("detail").GetString() == "nested";
        if (invocation.CommandKey == CommandKeys.DropboxRoutes) return previews is [false] && output.ToString().Contains("count");
        if (invocation.CommandKey == CommandKeys.DevicesList)
            return previews is [false] && exit.ExitCode == CliSyntax.TransientExitCode && output.ToString().Contains("Desk") && error.ToString().Trim() == Text.Get(TextKey.DeviceHistoryOffline);
        if (invocation.CommandKey == CommandKeys.Activity)
            return previews.Count == (invocation.Value(OptionKeys.Device) == null ? 1 : 2) && exit.ExitCode == CliSyntax.TransientExitCode && error.ToString().Trim() == ApiResult.Unreadable &&
                JsonSerializer.Deserialize<ActivityPage>(output.ToString(),ApiWire.Json) is { Rows.Length: 0, Next.Action: ActivityRead.Older, Next.Positions: [{ Before:17, Head.RecordEnd:17 }], OlderAvailable: false };
        return Renames(invocation) || Excludes(invocation) ? previews is [true, false] : previews.Count != 0;
    }

    private static bool Renames(CliInvocation invocation) => invocation.CommandKey is CommandKeys.NoticesRename or CommandKeys.NoticesRenameAll;
    private static bool Excludes(CliInvocation invocation) => invocation.CommandKey is CommandKeys.NoticesExclude or CommandKeys.NoticesKeepDropboxAll;

    // The host's answer to one call; a call of the expected method is checked and its preview flag kept.
    private static ApiResult Reply(CliInvocation invocation, string method, ApiCall call, List<bool> previews)
    {
        if (call.Method == CliSyntax.Method(nameof(DeviceFollow))) {
            Check.Require(previews.Count == 0 && ApiWire.Input<DeviceFollow>(call.Params) is { Account: "a", Device: "d", Ask: true, Once: true }, "The device was not asked once before its page");
            previews.Add(false);
            return new(ApiResult.Ok);
        }
        if (call.Method == method) {
            if (invocation.CommandKey == CommandKeys.MuteNotice) Check.Require(ApiWire.Input<SetIgnored>(call.Params) is {Mute:true,Ignored:false,Notice:null},"Mute must not depend on a notice");
            if (invocation.CommandKey == CommandKeys.RestoreNotice) Check.Require(ApiWire.Input<SetIgnored>(call.Params) is {Mute:false,Ignored:false,Notice:Sample},"Restore omitted the listed reason");
            bool preview = call.Params.TryGetProperty("preview", out var flag) && flag.GetBoolean();
            previews.Add(preview);
            if (method == "account.list") {
                Check.Require(ApiWire.Input<AccountList>(call.Params).Id == null, "Unexpected account filter");
                return new(ApiResult.Ok, new[] { new AccountInfo("a"), new AccountInfo("b", Provider: CliSyntax.GoogleService, Verified: false) });
            }
            if (invocation.CommandKey == CommandKeys.AccountsConnect) {
                Check.Require(ApiWire.Input<ConnectAccount>(call.Params) == new ConnectAccount(invocation.Value(OptionKeys.Service),
                    invocation.Value(OptionKeys.ClientFile), invocation.Value(OptionKeys.Account)), "wrong connection frame");
                return new(ApiResult.Ok, new AccountId(Sample));
            }
            if (invocation.CommandKey == CommandKeys.DropboxApi) {
                var request = ApiWire.Input<DropboxCall>(call.Params);
                Check.Require(request.Preview == invocation.IsPreview && request.Route == invocation.Value(OptionKeys.Route),"wrong Dropbox frame");
                return new(ApiResult.Failed,new {route=request.Route,status=409,error_summary="sample",error=new {detail="nested"}});
            }
            if (invocation.CommandKey == CommandKeys.DropboxRoutes) return new(ApiResult.Ok,new {count=1});
            if (invocation.CommandKey == CommandKeys.DevicesList) {
                Check.Require(ApiWire.Input<DeviceList>(call.Params).Account == "a", "wrong account of the devices");
                return new(ApiResult.Partial,new[] { new DeviceInfo("a","d","Desk",new Dictionary<string,string>()) },Refusal: TextKey.DeviceHistoryOffline);
            }
            if (invocation.CommandKey == CommandKeys.Activity) {
                var request = ApiWire.Input<ActivityRequest>(call.Params);
                Check.Require(request is { Action: ActivityRead.Open, Pair: "p", Account: "a", Query.Search: "hit" } &&
                    request.Query.Show == ActivityFilter.DefaultShow && request.Device == invocation.Value(OptionKeys.Device) && call.Instance == Sample,"wrong Activity selection or instance");
                var next = request with { Action = ActivityRead.Older, Anchor = [], Positions = [new("p","log",42,17,42,Head:new("p","log",0,17),HeadAt:DateTimeOffset.UnixEpoch)] };
                return new(ApiResult.Partial,new ActivityPage([],next,false),ApiResult.Unreadable);
            }
            if (Renames(invocation) || Excludes(invocation)) {
                if (!preview) return new(ApiResult.Ok, NoticeActionResult.Of([NoticeActionResult.Done]));
                if (Renames(invocation)) return new(ApiResult.Ok, new Page<RenameLine>([new(Sample, Sample, Sample, Sample, Sample)], null));
                return new(ApiResult.Ok, new Page<FolderStateOutcome>([new(Sample, FolderStateChange.Synced, FolderStateChange.Synced, false,
                    FolderStateChange.DropboxOnly, FolderStateOutcome.RemovePc, null, null, FolderStateOutcome.NotKnown, [], [])], null));
            }
        }
        return call.Method == CliSyntax.Method(CommandKeys.Status) ? new(ApiResult.Ok, new HostInfo(Sample, ApiWire.Version, [], HostInfo.Ready, null, 0))
            : call.Method == CliSyntax.Method(CommandKeys.Notices) ? new(ApiResult.Ok, new Page<ItemInfo>([new(Sample, Sample, Actions: [NoticeOffer.Retry, NoticeOffer.Ignore, NoticeOffer.Restore])], null)) : new(ApiResult.Absent);
    }
}
