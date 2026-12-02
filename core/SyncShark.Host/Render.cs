using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;

namespace SyncShark.Host;

public sealed class Render
{
    internal static async Task OnlineOnly(PairDef pair, bool paused, IObservedStore items, TextWriter output, CancellationToken ct)
    {
        await output.WriteLineAsync((pair.Name + (paused ? "  " + Text.Get(TextKey.OnlineOnlyPaused) : "")).AsMemory(), ct);
        var (rows, exclusions) = await items.OnlineOnlyListAsync(pair.Id, ct);
        var excluded = new PrefixSet();
        foreach (var rule in exclusions.OrderBy(e => e.Path.Length))
            if (!excluded.Covers(rule.Path)) excluded.Add(rule.Path);
        var reported = new HashSet<string>(PathNames.Comparer);
        Task Line(string path, TextKey state, bool outside, bool stale = false) => output.WriteLineAsync((path + "  " + Text.Get(state) +
            (stale ? "  " + Text.Get(TextKey.OnlineOnlyLastObserved) : "") + (outside ? "  " + Text.Get(TextKey.OnlineOnlyExcluded) : "")).AsMemory(), ct);
        await foreach (var row in rows) {
            var path = PathNames.NormalizeRelative(PathNames.Folder(row.Path) + (row.LocalName ?? PathNames.Name(row.Path)));
            LocalFacts? current; bool stale;
            try { current = LocalStat.Read(Path.Combine(pair.LocalRoot, path)); stale = current?.Size < 0; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { current = row.Local; stale = true; }
            if (current == null) continue;
            var outside = excluded.Covers(path);
            await Line(path, State(stale ? row.Local! : current), outside, stale);
            if (outside) reported.Add(path);
        }
        if (pair.Roots == null) return;
        foreach (var path in excluded.Keys)
            await foreach (var batch in LocalWalk.WalkAsync(pair.LocalRoot, pair.Roots, path, ct))
                foreach (var name in batch.Seen) {
                    if (name.Facts is not {} facts || reported.Contains(name.Path)) continue;
                    var state = State(facts);
                    if (state is TextKey.OnlineOnlyPointer or TextKey.OnlineOnlyKeepPending or TextKey.OnlineOnlyPushedFolder or TextKey.OnlineOnlyKeptFolder)
                        await Line(name.Path, state, true);
                }
    }

    private static TextKey State(LocalFacts facts)
    {
        bool kept = facts.Cloud.HasFlag(LocalFacts.Pinned), pushed = facts.Cloud.HasFlag(LocalFacts.Unpinned);
        if (facts.IsFolder) return pushed ? TextKey.OnlineOnlyPushedFolder : kept ? TextKey.OnlineOnlyKeptFolder : TextKey.OnlineOnlyResident;
        if (LocalFacts.IsOnlineOnlyAttributes(facts.Cloud)) return kept ? TextKey.OnlineOnlyKeepPending : TextKey.OnlineOnlyPointer;
        return pushed ? TextKey.OnlineOnlyFreePending : TextKey.OnlineOnlyResident;
    }

    public static async Task Notice(Notice notice, PairDef pair, IObservedStore items, TextWriter output, CancellationToken ct, bool hidden = false)
    {
        var path = notice.Path ?? pair.Name;
        var known = Enum.TryParse<TextKey>(notice.Error, out var key) && key.ToString() == notice.Error && Enum.IsDefined(key);
        var reason = known ? Text.Get(key, (TextArg.Path, path), (TextArg.Account, pair.ConnectionId),
            (TextArg.Message, notice.Argument ?? "")) : notice.Error;
        if (known && key == TextKey.FailLocalInUse && !string.IsNullOrWhiteSpace(notice.Argument))
            reason = Text.Get(TextKey.FileHolderKnown, (TextArg.Message, reason), (TextArg.Holder, notice.Argument!));
        await output.WriteLineAsync((path + ": " + reason).AsMemory(), ct);
        if (notice.Path == null) return;
        await output.WriteLineAsync(Text.Get(hidden ? TextKey.NoticeRestoreAction : TextKey.NoticeItemActions).AsMemory(), ct);
        if (!hidden && known && key == TextKey.RecycleUnavailable)
            await output.WriteLineAsync((notice.Argument is {} version && SyncShark.Core.Act.RecycleRefusal.BoundHash(pair, notice.Item, version) != null ?
                Text.Get(TextKey.NoticeDeleteAction, (TextArg.Pair, pair.Id), (TextArg.Value, version)) :
                Text.Get(TextKey.NoticeRetryRefusal)).AsMemory(), ct);
        if (!known || key != TextKey.InfoFolderKept || notice.Path == null) return;
        var root = PathNames.Key(path);
        await foreach (var row in items.SubtreeAsync(pair.Id, root, ct))
            if (row.Key != root && (row.Local != null || row.Remote != null)) await output.WriteLineAsync(row.Path.AsMemory(), ct);
        foreach (var rule in pair.Rules.Exclusions.Where(e => PathNames.IsSelfOrUnderKey(PathNames.Key(e.Path), root)))
            await output.WriteLineAsync(CommandText.Excluded(rule).AsMemory(), ct);
    }
}
