extern alias cli;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using cli::SyncShark.Cli.Shared;
using cli::SyncShark.Cli.Shared.Api;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Checks every published commandâ€™s usage against both its help and its capability row.</summary>
public static class CliParityChecks
{
    public static async Task Run()
    {
        var document = await File.ReadAllLinesAsync(CoreLayoutChecks.Arguments.Inventory);
        using var stream = typeof(Text).Assembly.GetManifestResourceStream(ResourceNames.Cli) ?? throw new InvalidDataException(ResourceNames.Cli);
        using var catalog = JsonDocument.Parse(stream);
        var rows = catalog.RootElement.GetProperty("commands").EnumerateArray().Select(x =>
            (Name: x.GetProperty("command").GetString()!, Usage: x.GetProperty("usage").GetString()!)).ToArray();
        string[] api = ["dropbox","api","--account","a","--route","files/delete_v2"];
        Check.Require(CliSyntax.Parse(api) is { IsPreview:true } dry && await Sends(dry,"dropbox.api") &&
            CliSyntax.Parse([..api,"--confirm"]) is { IsPreview:false } send && await Sends(send,"dropbox.api") &&
            CliSyntax.Parse(["dropbox","routes","--search","files"]) is {} list && CliSyntax.IsRead(list.CommandKey) && await Sends(list,"dropbox.routes") &&
            CliCatalogResource.ChangingMethods(catalog.RootElement).Contains("dropbox.api"),"Dropbox action, preview or route listing was misrouted");
        Check.Require(CliSyntax.Parse(["activity","--pair","p","--account","a","--search","hit"]) is {} activity &&
            CliSyntax.IsRead(activity.CommandKey) && CliSyntax.Method(activity.CommandKey) == "activity.page" &&
            CliSyntax.Parse(["activity","--confirm"]) == null && await Sends(activity,"activity.page"),"Activity was not a single host read");
        Check.Require(CliSyntax.Parse(["bin","empty"]) is {} preview && !preview.Flag(OptionKeys.Confirm) &&
            CliSyntax.Parse(["bin","empty","--confirm"]) is {} confirm && confirm.Flag(OptionKeys.Confirm) &&
            CliSyntax.Method(confirm.CommandKey) == "bin.empty", "Bin confirmation must be explicit");
        Check.Require(CliSyntax.Parse(["update"]) is { CommandKey: CommandKeys.Update, IsPreview: true } &&
            CliSyntax.Parse(["update", "--confirm"]) is { CommandKey: CommandKeys.Update, IsPreview: false } &&
            !CliCatalogResource.Methods(catalog.RootElement).ContainsKey(CommandKeys.Update), "Update must be local and require explicit confirmation");
        Check.Require(CliSyntax.Parse(["drives","install"])==null,"Drive support must not require a separate install command");
        Check.Require(rows.Length > 0 && rows.Select(x => x.Name).Distinct().Count() == rows.Length, "Empty or duplicate command registry");
        // Each of those commands, run through the CLI, sends its action's method; an alias moved to another command is caught.
        var unrouted = await Unrouted(catalog.RootElement);
        Check.Require(unrouted == null, unrouted ?? "");
        foreach (var (key, alias) in new[] { ("ItemRename", CommandKeys.Logs), ("PairSetPaused", CommandKeys.Retry) })
        {
            var wrong = JsonNode.Parse(catalog.RootElement.GetRawText())!;
            wrong["operations"]!.AsArray().Single(o => o!["key"]!.GetValue<string>() == key)!["cli"] = new JsonArray(alias);
            using var mutated = JsonDocument.Parse(wrong.ToJsonString());
            Check.Require(await Unrouted(mutated.RootElement) != null, $"The routing check passed {key} pointed at {alias}");
        }
        var relabelled = JsonNode.Parse(catalog.RootElement.GetRawText())!;
        var rename = relabelled["operations"]!.AsArray().Single(o => o!["key"]!.GetValue<string>() == "ItemRename")!;
        rename["kind"] = "read";
        rename["cli"] = new JsonArray();
        using var readOnly = JsonDocument.Parse(relabelled.ToJsonString());
        Check.Require(await Unrouted(readOnly.RootElement) != null, "Rename passed as a client-only read");
        foreach (var row in rows)
            Check.Require(document.Count(line => line.StartsWith($"| `{row.Name}` | `{row.Usage.Replace("|", "\\|")}` |", StringComparison.Ordinal)) == 1, row.Name);
        foreach (var verb in new[] { "mute", "restore", "exclude", "delete", "rename" })
            Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["notices", verb, "--pair", "p"]) == null,
                $"Notice {verb} accepted an unspecified path");
        Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["notices", "delete", "--pair", "p", "--rel", "x"]) == null,
            "Permanent delete accepted no refusal version");
        foreach (var verb in new[] { "retry", "ignore" })
            Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse([verb, "--pair", "p", "--rel", "x"]) != null &&
                cli::SyncShark.Cli.Shared.CliSyntax.Parse(["notices", verb, "--pair", "p", "--rel", "x"]) == null, verb);
        foreach (var verb in new[] { "exclude", "include" })
            Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["pairs", verb, "--pair", "p"], out var error) == null &&
                error == $"pairs {verb} requires --rel <path>.", verb);
        foreach (var verb in new[] { "make online-only", "keep on this pc" }) {
            var words = verb.Split(' ');
            Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse([..words, "--pair", "p", "--rel", "folder/file"]) != null &&
                cli::SyncShark.Cli.Shared.CliSyntax.Parse([..words, "--pair", "p"]) == null, verb);
        }
        Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["pairs", "rename", "--pair", "p"]) == null &&
            cli::SyncShark.Cli.Shared.CliSyntax.Parse(["pairs", "rename", "--name", "New name"]) == null, "Rename requires both ID and name");
        foreach (var choice in new[] { "sync-shark", "dropbox" })
            Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["pairs", "explorer-icon", "--pair", "p", "--choice", choice]) != null, choice);
        foreach (var choice in new[] { "cancel", "download", "now" })
            Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["pairs", "remove", "--pair", "p", "--choice", choice]) != null, choice);
        Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["pairs", "remove", "--pair", "p"]) != null &&
            cli::SyncShark.Cli.Shared.CliSyntax.Parse(["pairs", "new-files", "--pair", "p"]) == null, "Remove offers choices; new-files requires one");
        Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["pairs","account","--pair","p","--account","a","--path","/New","--local",@"C:\Folder"])!=null,"Endpoint change accepts the local root");
        string[] create = ["folders", "create", "--account", "a", "--path", "/"];
        Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse([..create,"--name","Child"]) != null &&
            cli::SyncShark.Cli.Shared.CliSyntax.Parse(create) == null && new[]{"..","a/b",@"a\b"}.All(name =>
                cli::SyncShark.Cli.Shared.CliSyntax.Parse([..create,"--name",name]) == null), "Folder creation needs one child name");
        var help = cli::SyncShark.Cli.Shared.CliSyntax.Help().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var row in rows) Check.Require(help.Contains(row.Usage, StringComparer.Ordinal), row.Usage);
    }

    // The first alias of an action whose command does not send the action's method, or null.
    private static async Task<string?> Unrouted(JsonElement root)
    {
        var options = root.GetProperty("options").EnumerateArray().ToDictionary(o => o.GetProperty("key").GetString()!);
        var commands = root.GetProperty("commands").EnumerateArray().GroupBy(c => c.GetProperty("key").GetString()!).ToDictionary(g => g.Key, g => g.First());
        var actions = commands.Keys.Where(k => !CliSyntax.IsRead(k) && k is not (CommandKeys.Logs or CommandKeys.Update or CommandKeys.HostStart)).ToHashSet();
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

    // The command with every option it takes, each with a value the CLI accepts.
    private static CliInvocation? Invocation(JsonElement command, Dictionary<string, JsonElement> options)
    {
        string[] Candidates(JsonElement option) => option.GetProperty("key").GetString() switch {
            OptionKeys.Days => ["1"], OptionKeys.Rules => [NoRules], OptionKeys.For => [PauseChoice.HalfHour], OptionKeys.Character => [Colon],
            _ => option.GetProperty("values").EnumerateArray().Select(v => v.GetString()!).DefaultIfEmpty(Sample).ToArray() };
        var args = new List<string>(command.GetProperty("command").GetString()!.Split(' ')); string[] choices = [];
        foreach (var option in command.GetProperty("options").EnumerateArray().Select(k => options[k.GetString()!]))
        {
            var flag = option.GetProperty("flag").GetString()!;
            if (!option.GetProperty("takesValue").GetBoolean()) args.Add(flag);
            else if (option.GetProperty("key").GetString() == OptionKeys.Choice) choices = Candidates(option);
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
        var name = Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var connecting = server.WaitForConnectionAsync(); await client.ConnectAsync(); await connecting;
        var previews = new List<bool>();
        bool rename = invocation.CommandKey is CommandKeys.NoticesRename or CommandKeys.NoticesRenameAll;
        bool exclude = invocation.CommandKey is CommandKeys.NoticesExclude or CommandKeys.NoticesKeepDropboxAll;
        ApiResult Reply(ApiCall call) {
            if (call.Method == method) {
                if (invocation.CommandKey == CommandKeys.MuteNotice) Check.Require(ApiWire.Input<SetIgnored>(call.Params) is {Mute:true,Ignored:false,Notice:null},"Mute must not depend on a notice");
                if (invocation.CommandKey == CommandKeys.RestoreNotice) Check.Require(ApiWire.Input<SetIgnored>(call.Params) is {Mute:false,Ignored:false,Notice:Sample},"Restore omitted the listed reason");
                bool preview = call.Params.TryGetProperty("preview", out var flag) && flag.GetBoolean();
                previews.Add(preview);
                if (invocation.CommandKey == CommandKeys.DropboxApi) {
                    var request = ApiWire.Input<DropboxCall>(call.Params);
                    Check.Require(request.Preview == invocation.IsPreview && request.Route == invocation.Value(OptionKeys.Route),"wrong Dropbox frame");
                    return new(ApiResult.Failed,new {route=request.Route,status=409,error_summary="sample",error=new {detail="nested"}});
                }
                if (invocation.CommandKey == CommandKeys.DropboxRoutes) return new(ApiResult.Ok,new {count=1});
                if (invocation.CommandKey == CommandKeys.Activity) {
                    var request = ApiWire.Input<ActivityRequest>(call.Params);
                    Check.Require(request is { Action: ActivityRead.Open, Pair: "p", Account: "a", Query.Search: "hit" } &&
                        request.Query.Show == ActivityFilter.DefaultShow && call.Instance == Sample,"wrong Activity selection or instance");
                    var next = request with { Action = ActivityRead.Older, Anchor = [], Positions = [new("p","log",42,17,42,Head:new("p","log",0,17),HeadAt:DateTimeOffset.UnixEpoch)] };
                    return new(ApiResult.Partial,new ActivityPage([],next,false),ApiResult.Unreadable);
                }
                if (rename || exclude) {
                    if (!preview) return new(ApiResult.Ok, NoticeActionResult.Of([NoticeActionResult.Done]));
                    if (rename) return new(ApiResult.Ok, new Page<RenameLine>([new(Sample, Sample, Sample, Sample, Sample)], null));
                    return new(ApiResult.Ok, new Page<FolderStateOutcome>([new(Sample, FolderStateChange.Synced, FolderStateChange.Synced, false,
                        FolderStateChange.DropboxOnly, FolderStateOutcome.RemovePc, null, null, FolderStateOutcome.NotKnown, [], [])], null));
                }
            }
            return call.Method == CliSyntax.Method(CommandKeys.Status) ? new(ApiResult.Ok, new HostInfo(Sample, ApiWire.Version, [], HostInfo.Ready, null, 0))
                : call.Method == CliSyntax.Method(CommandKeys.Notices) ? new(ApiResult.Ok, new Page<ItemInfo>([new(Sample, Sample, Actions: [NoticeOffer.Retry, NoticeOffer.Ignore, NoticeOffer.Restore])], null)) : new(ApiResult.Absent);
        }
        var serving = Task.Run(async () => {
            try {
                while (true) {
                    var call = JsonSerializer.Deserialize<ApiCall>((await PipeFrame.ReadAsync(server, default)).AsSpan(1), ApiExchange.Reply)!;
                    if (invocation.CommandKey == CommandKeys.Activity && call.Method == method)
                        await PipeFrame.WriteAsync(server,ApiWire.Frame(PipeFrame.Output,DateTime.UnixEpoch),default);
                    await PipeFrame.WriteAsync(server, ApiWire.ResultFrame(Reply(call)), default);
                }
            } catch (IOException) { }
        });
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await new cli::SyncShark.Cli.CliExchange(client,invocation,output,error,default).Run();
        client.Dispose(); await serving;
        if (invocation.CommandKey == CommandKeys.DropboxApi)
            return previews.SequenceEqual([invocation.IsPreview]) && exit.ExitCode == CliSyntax.TransientExitCode && output.ToString().Length == 0 &&
                JsonDocument.Parse(error.ToString()).RootElement.GetProperty("error").GetProperty("detail").GetString() == "nested";
        if (invocation.CommandKey == CommandKeys.DropboxRoutes) return previews is [false] && output.ToString().Contains("count");
        if (invocation.CommandKey == CommandKeys.Activity)
            return previews is [false] && exit.ExitCode == CliSyntax.TransientExitCode && error.ToString().Trim() == ApiResult.Unreadable &&
                JsonSerializer.Deserialize<ActivityPage>(output.ToString(),ApiWire.Json) is { Rows.Length: 0, Next.Action: ActivityRead.Older, Next.Positions: [{ Before:17, Head.RecordEnd:17 }], OlderAvailable: false };
        return rename || exclude ? previews is [true, false] : previews.Count != 0;
    }
}
