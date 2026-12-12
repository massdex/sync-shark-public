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
        Check.Require(CliSyntax.Parse(["bin","empty"]) is {} preview && !preview.Flag(OptionKeys.Confirm) &&
            CliSyntax.Parse(["bin","empty","--confirm"]) is {} confirm && confirm.Flag(OptionKeys.Confirm) &&
            CliSyntax.Method(confirm.CommandKey) == "bin.empty", "Bin confirmation must be explicit");
        Check.Require(CliSyntax.Parse(["drives","install"])==null,"Drive support must not require a separate install command");
        Check.Require(rows.Length > 0 && rows.Select(x => x.Name).Distinct().Count() == rows.Length, "Empty or duplicate command registry");
        // Every action has a CLI command: no client-only exception exists for a method that changes state.
        foreach (var op in catalog.RootElement.GetProperty("operations").EnumerateArray())
            Check.Require(op.GetProperty("kind").GetString() != Act || op.GetProperty("cli").GetArrayLength() > 0,
                "Action without a CLI command: " + op.GetProperty("method").GetString());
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
        foreach (var row in rows)
            Check.Require(document.Count(line => line.StartsWith($"| `{row.Name}` | `{row.Usage.Replace("|", "\\|")}` |", StringComparison.Ordinal)) == 1, row.Name);
        foreach (var verb in new[] { "restore", "exclude", "delete", "rename" })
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

    private const string Act = "act";

    // The first alias of an action whose command does not send the action's method, or null.
    private static async Task<string?> Unrouted(JsonElement root)
    {
        var options = root.GetProperty("options").EnumerateArray().ToDictionary(o => o.GetProperty("key").GetString()!);
        var commands = root.GetProperty("commands").EnumerateArray().GroupBy(c => c.GetProperty("key").GetString()!).ToDictionary(g => g.Key, g => g.First());
        foreach (var op in root.GetProperty("operations").EnumerateArray().Where(o => o.GetProperty("kind").GetString() == Act))
            foreach (var alias in op.GetProperty("cli").EnumerateArray().Select(a => a.GetString()!))
            {
                var method = op.GetProperty("method").GetString()!;
                if (!commands.TryGetValue(alias, out var command) || Invocation(command, options) is not { } invocation || !(await Sent(invocation)).Contains(method))
                    return $"{alias} does not send {method}";
            }
        return null;
    }

    // The command with every option it takes, each with a value the CLI accepts.
    private static CliInvocation? Invocation(JsonElement command, Dictionary<string, JsonElement> options)
    {
        string[] Candidates(JsonElement option) => option.GetProperty("key").GetString() switch {
            OptionKeys.Rules => [NoRules], OptionKeys.For => [PauseChoice.HalfHour], OptionKeys.Character => [Colon],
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

    // Runs one invocation through the CLI against a host that is ready, lists one notice at the sample path offering Retry, Ignore and Restore,
    // and refuses everything else.
    private static async Task<List<string>> Sent(CliInvocation invocation)
    {
        var name = Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var connecting = server.WaitForConnectionAsync(); await client.ConnectAsync(); await connecting;
        var methods = new List<string>();
        ApiResult Reply(string method) => method == CliSyntax.Method(CommandKeys.Status) ? new(ApiResult.Ok, new HostInfo(Sample, ApiWire.Version, [], HostInfo.Ready, null, 0))
            : method == CliSyntax.Method(CommandKeys.Notices) ? new(ApiResult.Ok, new Page<ItemInfo>([new(Sample, Sample, Actions: [NoticeOffer.Retry, NoticeOffer.Ignore, NoticeOffer.Restore])], null)) : new(ApiResult.Absent);
        var serving = Task.Run(async () => {
            try {
                while (true) {
                    var call = JsonSerializer.Deserialize<ApiCall>((await PipeFrame.ReadAsync(server, default)).AsSpan(1), ApiExchange.Reply)!;
                    methods.Add(call.Method);
                    await PipeFrame.WriteAsync(server, ApiWire.ResultFrame(Reply(call.Method)), default);
                }
            } catch (IOException) { }
        });
        await new cli::SyncShark.Cli.CliExchange(client, invocation, TextWriter.Null, TextWriter.Null, default).Run();
        client.Dispose(); await serving;
        return methods;
    }
}
