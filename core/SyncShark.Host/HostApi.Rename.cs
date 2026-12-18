using System.Diagnostics;
using System.Globalization;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Decide;

namespace SyncShark.Host;

public sealed partial class HostApi
{
    /// <summary>item.rename: a Preview maps notice rows to one line per target and checks the whole set against the host's records;
    /// a Confirm runs the previewed lines in the pair's next ordered turn and replies a count per outcome word.</summary>
    private async Task<ApiResult> RenameItems(ItemRename p,CancellationToken ct) {
        var started = Stopwatch.GetTimestamp();
        var pair = await Pair(p.Pair,ct); var rows = p.Rows ?? throw new ArgumentException(nameof(p.Rows)); string? next = null;
        if (p.Part is {} part && !PathNames.IsWindowsPart(part) || p.Replacement is {} replacement && (replacement.Length == 0 || PathNames.RefusedCharacter(replacement) != null))
            throw new ArgumentException(nameof(p.Replacement));
        if (p.GroupBy != null || p.Group != null || p.Search != null) {
            // A whole group is previewed from one page of its rows; a page with a Next means the group does not fit one step.
            if (!p.Preview || rows.Count != 0 || p.Group == null) throw new ArgumentException(nameof(p.Group));
            var listed = await Page(Items(pair,new(p.Pair,ItemList.Notices,GroupBy:p.GroupBy,Group:p.Group,Search:p.Search),ct),ct);
            if (listed.Value is not Page<ItemInfo> page) return listed;
            rows = [.. page.Items.Where(i => i.Path != null).Select(i => new RenameLine(i.Path!,i.Code!))]; next = page.Next;
        }
        if (!p.Preview) return await ConfirmRenames(pair,rows,ct);
        var preview = host.Store!.Pairs.Lookup(pair.Id,(find,visible,load) => Preview(p,rows,next,find,visible,load));
        host.CurrentLog(pair.Id)?.Line(LogLine.Of(nameof(RunEventKind.Stage),nameof(Preview),"",Text.Get(TextKey.RecordStageDetail,
            (TextArg.Count,rows.Count.ToString(CultureInfo.InvariantCulture)),
            (TextArg.Elapsed,Stopwatch.GetElapsedTime(started).TotalMilliseconds.ToString("F0",CultureInfo.InvariantCulture))),LogLine.EndedOutcome));
        return preview;
    }
    private static ApiResult Preview(ItemRename p,IReadOnlyList<RenameLine> rows,string? next,Func<string,ItemRow?> find,Func<string,ItemRow?> visible,Action<IEnumerable<string>> load) {
        load(rows.Select(r => PathNames.Key(PathNames.NormalizeInventoryPath(r.Path))));
        // A pass that reads no rows names every key the lines and their checks look up, so one batched read serves them all.
        var keys = new List<string>();
        var named = Lines(p,rows,key => { keys.Add(key); return null; },visible).Where(l => l.Rename != null).Select(l => l.Rename!);
        load(keys.Concat(named.SelectMany(r => new[] { PathNames.Key(r.Target),RenameChecks.NewKey(r) })));
        var lines = Lines(p,rows,find,visible);
        var renames = lines.Where(l => l.Rename != null).Select(l => l.Rename!).ToArray();
        var checks = RenameChecks.Check(renames,visible,find);
        var refusals = renames.Select((r,i) => (r,checks[i].Refusal)).ToDictionary(x => x.r,x => x.Refusal);
        return new(ApiResult.Ok,new Page<RenameLine>([.. lines.Select(l => l.Rename is {} r
            ? new RenameLine(l.Asked.Path,l.Asked.Notice,r.Target,r.Id,r.NewName,refusals[r] is {} refusal ? NoticeActionResult.Word(refusal) : null)
            : l.Asked with { Outcome = NoticeActionResult.Changed })],next));
    }
    // One line per target, from the first notice that names it; a line sent again keeps its target, id and edited new name.
    private static List<(RenameLine Asked,Rename? Rename)> Lines(ItemRename p,IReadOnlyList<RenameLine> rows,Func<string,ItemRow?> find,Func<string,ItemRow?> visible) {
        var lines = new List<(RenameLine Asked,Rename? Rename)>(); var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows) {
            var path = PathNames.NormalizeInventoryPath(row.Path);
            var resolved = visible(path) is { LastError: {} note } && note.Split('\t',2)[0] == row.Notice ? RenameChecks.Resolve(path,note,find,p.Part,p.Replacement) : null;
            if (resolved != null && !targets.Add(PathNames.Key(resolved.Target))) continue;
            lines.Add((row,resolved == null ? null : resolved with { Target = row.Target ?? resolved.Target, Id = row.Id ?? resolved.Id, NewName = row.NewName ?? resolved.NewName }));
        }
        return lines;
    }
    // The host does not hold its gate while the turn runs, as for a Repair.
    private async Task<ApiResult> ConfirmRenames(PairDef pair,IReadOnlyList<RenameLine> rows,CancellationToken ct) {
        var renames = rows.Select(r => new Rename(NoticePath(r.Path,r.Notice),r.Notice,PathNames.NormalizeInventoryPath(r.Target ?? throw new ArgumentException(nameof(r.Target))),
            r.Id ?? throw new ArgumentException(nameof(r.Id)),r.NewName ?? throw new ArgumentException(nameof(r.NewName)))).ToArray();
        Task<IReadOnlyList<RenameOutcome>?> waiting;
        await host.Gate.WaitAsync(ct);
        try {
            if (host.StartupState != HostInfo.Ready) return new(ApiResult.NotReady,Reason:host.Refusal);
            waiting = host.Names.Rename(pair,renames,ct);
        }
        finally { host.Gate.Release(); }
        return await waiting is {} done ? new(ApiResult.Ok,NoticeActionResult.Of(done.Select(NoticeActionResult.Word))) : new(ApiResult.NotReady);
    }
}
