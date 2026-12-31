using System.Globalization;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using static SyncShark.Cli.Shared.CommandKeys;

namespace SyncShark.Cli;

/// <summary>Prints what a read command lists: pairs and their rules, status, notices, online-only items, accounts, drives, other devices and Dropbox routes.</summary>
internal sealed class CliLists(CliCalls calls, CliInvocation cmd, TextWriter output, CancellationToken ct)
{
    private string Key => cmd.CommandKey;

    internal async Task Write()
    {
        switch (Key)
        {
            case CommandKeys.DropboxRoutes:
                await WriteJson(new DropboxRoutes(cmd.Value(OptionKeys.Search)));
                break;
            case FailedSaveNotices:
                await WriteJson(new Empty());
                break;
            case AccountsList:
                await WriteJson(new AccountList());
                break;
            case DevicesList:
                await WriteDevices();
                break;
            case DrivesList:
                await WriteDrives();
                break;
            default:
                await WritePairs();
                break;
        }
    }

    // A name may hold a line break or a character that controls the display: every line of a list stays one line.
    private Task WriteLine(string line) => output.WriteLineAsync(LogLine.EscapeDisplay(line));

    private async Task WriteJson(object request) =>
        await output.WriteLineAsync(CliCalls.Value<JsonElement>(await calls.Call(Key, request)).GetRawText());

    // An account that cannot be reached does not hide the devices of the others.
    private async Task WriteDevices()
    {
        var result = await calls.Stream(Key, new DeviceList(cmd.Value(OptionKeys.Account)), null);
        if (result.Status is ApiResult.Ok or ApiResult.Partial) await output.WriteLineAsync(CliCalls.Value<JsonElement>(result).GetRawText());
        if (!result.IsOk()) throw new CallFailed(result);
    }

    private async Task WriteDrives()
    {
        var rows = CliCalls.Value<DriveStateRow[]>(await calls.Call(Key, new Empty()));
        var ready = await DriveProgram.RuntimeReady(DriveProgram.Run, ct);
        await output.WriteLineAsync(JsonSerializer.Serialize(rows.Select(row => row with { RuntimeReady = ready }), ApiWire.Json));
    }

    private async IAsyncEnumerable<PairInfo> Pairs()
    {
        if (cmd.Value(OptionKeys.Pair) is { } id)
        {
            yield return CliCalls.Value<PairInfo>(await calls.Call(PairsExclusions, new PairId(id, DefinitionOnly: Key != Status)));
            yield break;
        }
        await foreach (var pair in calls.Pages<PairInfo>(PairsList, after => new PageFrom(after, DefinitionOnly: Key != Status))) yield return pair;
    }

    private async Task WritePairs()
    {
        bool any = false, diskFull = false;
        await foreach (var info in Pairs())
        {
            any = true;
            var pair = info.Definition;
            switch (Key)
            {
                case PairsList:
                    await WriteLine(CommandText.Pair(pair));
                    break;
                case Status:
                    diskFull |= info.Phase == nameof(PairPhase.DiskFull);
                    await WriteStatus(info);
                    await WriteExclusions(pair);
                    break;
                case PairsExclusions:
                    await WriteExclusions(pair);
                    break;
                case IgnoresList:
                    await output.WriteLineAsync(CommandText.Ignores(pair with { Name = LogLine.EscapeDisplay(pair.Name) }));
                    break;
                case OnlineOnlyList:
                    await WriteOnlineOnly(info);
                    break;
                case Notices or IgnoredNotices:
                    await WriteNotices(info);
                    break;
            }
        }
        if (!any && Key is Status or PairsList) await output.WriteLineAsync(Text.Get(TextKey.NoPairsYet));
        if (diskFull) await output.WriteLineAsync(Text.Get(TextKey.StatusDiskFull));
    }

    private async Task WriteStatus(PairInfo info)
    {
        var finished = info.LastSuccessfulFullEnd;
        var line = Text.Get(finished.HasValue ? TextKey.ResultStatusLine : TextKey.ResultStatusLineNever,
            (TextArg.Pair, info.Definition.Id), (TextArg.Name, info.Definition.Name),
            (TextArg.Finished, finished?.ToString(LogLine.TimestampFormat, CultureInfo.InvariantCulture) ?? ""),
            (TextArg.Count, CommandText.Count(info.Notices ?? throw new JsonException())));
        await WriteLine(line);
        if (info.ProblemText != null) await WriteLine(info.ProblemText);
    }

    private async Task WriteExclusions(PairDef pair)
    {
        foreach (var rule in pair.Rules.Exclusions) await WriteLine(CommandText.Excluded(rule));
    }

    private async Task WriteOnlineOnly(PairInfo info)
    {
        var pair = info.Definition;
        var excluded = pair.Rules.ExcludedPaths();
        void Header() => output.WriteLine(LogLine.EscapeDisplay(pair.Name) + (info.Running ? "" : "  " + Text.Get(TextKey.OnlineOnlyPaused)));
        try
        {
            await foreach (var item in calls.Pages<ItemInfo>(Key, after => new ItemList(pair.Id, ItemList.OnlineOnly, after), Header))
            {
                var line = item.Path + "  " + Text.Get(Enum.Parse<TextKey>(item.Residency!));
                if (item.LastObserved == true) line += "  " + Text.Get(TextKey.OnlineOnlyLastObserved);
                if (excluded.Covers(PathNames.Key(item.Path!))) line += "  " + Text.Get(TextKey.OnlineOnlyExcluded);
                await WriteLine(line);
            }
        }
        catch (CallFailed e) when (e.Result.Status == ApiResult.NotBound) { /* A pair without online-only files has nothing to list. */ }
    }

    private async Task WriteNotices(PairInfo info)
    {
        var pair = info.Definition;
        bool hidden = Key == IgnoredNotices, retry = info.RetryRefusal() == null;
        (string Offer, string Verb)[] commands = [(NoticeOffer.Retry, CliSyntax.Verb(Retry)), (NoticeOffer.Ignore, CliSyntax.Verb(Ignore)), (NoticeOffer.SyncAgain, CliSyntax.Verb(PairsInclude))];
        await foreach (var item in calls.Pages<ItemInfo>(Key, after => new ItemList(pair.Id, hidden ? ItemList.Ignored : ItemList.Notices, after)))
        {
            await WriteLine((item.Path ?? pair.Name) + ": " + item.Text);
            if (item.Path == null) continue;
            var actions = commands.Where(c => NoticeOffer.Row(item, hidden, c.Offer) && (retry || c.Offer != NoticeOffer.Retry)).Select(c => c.Verb);
            await output.WriteLineAsync(hidden ? Text.Get(TextKey.NoticeRestoreAction)
                : Text.Get(TextKey.NoticeItemActions, (TextArg.Value, string.Join(", ", actions))));
            if (NoticeOffer.Row(item, hidden, NoticeOffer.DeleteRefusedVersion))
                await output.WriteLineAsync(Text.Get(TextKey.NoticeDeleteAction, (TextArg.Pair, pair.Id), (TextArg.Value, item.Version!)));
            else if (!hidden && retry && item.Code == nameof(TextKey.RecycleUnavailable))
                await output.WriteLineAsync(Text.Get(TextKey.NoticeRetryRefusal));
            if (item.Code == nameof(TextKey.InfoFolderKept)) await WriteKept(pair, item.Path);
        }
    }

    private async Task WriteKept(PairDef pair, string folder)
    {
        await foreach (var child in calls.Pages<ItemInfo>(Key, after => new ItemList(pair.Id, ItemList.FolderKept, after, folder)))
            await WriteLine(child.Side == null
                ? child.Path!
                : Text.Get(TextKey.ResultStatusExclusion, (TextArg.Side, child.Side), (TextArg.Path, child.Path!)));
    }
}
