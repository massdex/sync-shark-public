using System.Globalization;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using static SyncShark.Cli.Shared.CommandKeys;

namespace SyncShark.Cli;

internal sealed partial class CliExchange
{
    private async IAsyncEnumerable<T> Pages<T>(string key, Func<string?,object> request, Action? firstPage = null) {
        string? after = null;
        do {
            var page = Value<Page<T>>(await Call(key,request(after)));
            if (after == null) firstPage?.Invoke();
            foreach (var item in page.Items) yield return item;
            if (page.Next != null && page.Next == after) throw new InvalidDataException(nameof(page.Next));
            after = page.Next;
        } while (after != null);
    }
    private async IAsyncEnumerable<PairInfo> Pairs() {
        if (Id != null) yield return Value<PairInfo>(await Call(PairsExclusions,new PairId(Id,DefinitionOnly:Key != Status)));
        else await foreach (var pair in Pages<PairInfo>(PairsList,a => new PageFrom(a,DefinitionOnly:Key != Status))) yield return pair;
    }
    private async Task Read() {
        if(Key==DrivesList) {
            var rows=Value<DriveStateRow[]>(await Call(Key,new Empty())); var ready=await DriveProgram.Run(InstallerNames.DriveProbe)==0;
            await output.WriteLineAsync(JsonSerializer.Serialize(rows.Select(row=>row with {RuntimeReady=ready}),ApiWire.Json)); return;
        }
        if(Key==FailedSaveNotices){await output.WriteLineAsync(Value<JsonElement>(await Call(Key,new Empty())).GetRawText());return;}
        bool any = false, diskFull = false;
        await foreach (var info in Pairs()) {
            any = true; var pair = info.Definition;
            switch (Key) {
                case PairsList: await output.WriteLineAsync(CommandText.Pair(pair)); break;
                case Status:
                    diskFull |= info.Phase == nameof(SyncShark.Core.Loop.PairPhase.DiskFull);
                    var status = Text.Get(info.LastSuccessfulFullEnd.HasValue ? TextKey.ResultStatusLine : TextKey.ResultStatusLineNever,
                        (TextArg.Pair,pair.Id),(TextArg.Name,pair.Name),(TextArg.Finished,info.LastSuccessfulFullEnd?.ToString(LogLine.TimestampFormat,CultureInfo.InvariantCulture) ?? ""),
                        (TextArg.Count,(info.Notices ?? throw new JsonException()).ToString(CultureInfo.InvariantCulture)));
                    await output.WriteLineAsync(status);
                    if (pair.LastError != null) await output.WriteLineAsync(pair.LastError);
                    goto case PairsExclusions;
                case PairsExclusions: foreach (var rule in pair.Rules.Exclusions) await output.WriteLineAsync(CommandText.Excluded(rule)); break;
                case IgnoresList: await output.WriteLineAsync(CommandText.Ignores(pair)); break;
                case OnlineOnlyList:
                    void Header() => output.WriteLine(pair.Name + (info.Running ? "" : "  " + Text.Get(TextKey.OnlineOnlyPaused)));
                    var excluded = pair.Rules.ExcludedPaths();
                    try { await foreach (var item in Pages<ItemInfo>(Key,a => new ItemList(pair.Id,ItemList.OnlineOnly,a),Header))
                        await output.WriteLineAsync(item.Path + "  " + Text.Get(Enum.Parse<TextKey>(item.Residency!)) +
                            (item.LastObserved == true ? "  " + Text.Get(TextKey.OnlineOnlyLastObserved) : "") +
                            (excluded.Covers(item.Path!) ? "  " + Text.Get(TextKey.OnlineOnlyExcluded) : ""));
                    } catch (Unsuccessful e) when (e.Result.Status == ApiResult.NotBound) { }
                    break;
                case Notices: case IgnoredNotices:
                    await WriteNotices(pair);
                    break;
            }
        }
        if (!any && Key is Status or PairsList) await output.WriteLineAsync(Text.Get(TextKey.NoPairsYet));
        if (diskFull) await output.WriteLineAsync(Text.Get(TextKey.StatusDiskFull));
    }
    private async Task WriteNotices(PairDef pair) {
        bool hidden = Key == IgnoredNotices;
        await foreach (var item in Pages<ItemInfo>(Key,a => new ItemList(pair.Id,hidden ? ItemList.Ignored : ItemList.Notices,a))) {
            await output.WriteLineAsync((item.Path ?? pair.Name) + ": " + item.Text);
            if (item.Path == null) continue;
            await output.WriteLineAsync(Text.Get(hidden ? TextKey.NoticeRestoreAction : TextKey.NoticeItemActions));
            if (!hidden && (NoticeOffer.Allows(item,NoticeOffer.DeleteRefusedVersion) || item.Code == nameof(TextKey.RecycleUnavailable))) await output.WriteLineAsync(NoticeOffer.Row(item,hidden,NoticeOffer.DeleteRefusedVersion) ?
                Text.Get(TextKey.NoticeDeleteAction,(TextArg.Pair,pair.Id),(TextArg.Value,item.Version!)) : Text.Get(TextKey.NoticeRetryRefusal));
            if (item.Code == nameof(TextKey.InfoFolderKept))
                await foreach (var child in Pages<ItemInfo>(Key,a => new ItemList(pair.Id,ItemList.FolderKept,a,item.Path)))
                    await output.WriteLineAsync(child.Side == null ? child.Path : Text.Get(TextKey.ResultStatusExclusion,(TextArg.Side,child.Side),(TextArg.Path,child.Path!)));
        }
    }
}
