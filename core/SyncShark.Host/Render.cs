using SyncShark.Cli.Shared;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;

namespace SyncShark.Host;

public sealed class Render
{
    internal static async Task OnlineOnly(PairDef pair, bool paused, IObservedStore items, TextWriter output, CancellationToken ct)
    {
        await output.WriteLineAsync((pair.Name + (paused ? "  " + Text.Get(TextKey.OnlineOnlyPaused) : "")).AsMemory(), ct);
        var excluded = pair.Rules.ExcludedPaths();
        await foreach (var row in items.OnlineOnlyListAsync(pair.Id, ct)) {
            if (Residency(pair,row) is {} state) await output.WriteLineAsync((state.Path + "  " + Text.Get(state.State) +
                (state.Stale ? "  " + Text.Get(TextKey.OnlineOnlyLastObserved) : "") + (excluded.Covers(state.Path) ? "  " + Text.Get(TextKey.OnlineOnlyExcluded) : "")).AsMemory(), ct);
        }
    }

    internal static (string Path, TextKey State, bool Stale)? Residency(PairDef pair,ItemRow row) {
        var path = PathNames.NormalizeRelative(PathNames.Folder(row.Path) + (row.LocalName ?? PathNames.Name(row.Path)));
        LocalFacts? current; bool stale;
        try { current = LocalStat.Read(Path.Combine(pair.LocalRoot,path)); stale = current?.Size < 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { current = row.Local; stale = true; }
        return current == null || (stale ? row.Local : current) is not {} facts ? null : (path,State(facts),stale);
    }
    private static TextKey State(LocalFacts facts)
    {
        bool kept = facts.Cloud.HasFlag(LocalFacts.Pinned), pushed = facts.Cloud.HasFlag(LocalFacts.Unpinned);
        if (facts.IsFolder) return pushed ? TextKey.OnlineOnlyPushedFolder : kept ? TextKey.OnlineOnlyKeptFolder : TextKey.OnlineOnlyResident;
        if (LocalFacts.IsOnlineOnlyAttributes(facts.Cloud)) return kept ? TextKey.OnlineOnlyKeepPending : TextKey.OnlineOnlyPointer;
        return pushed ? TextKey.OnlineOnlyFreePending : TextKey.OnlineOnlyResident;
    }

    internal static string Reason(Notice notice,PairDef pair,out TextKey key,out bool known) {
        var path = notice.Path ?? pair.Name;
        known = Enum.TryParse<TextKey>(notice.Error, out key) && key.ToString() == notice.Error && Enum.IsDefined(key);
        var reason = known ? Text.Get(key, (TextArg.Path, path), (TextArg.Account, pair.ConnectionId),
            (TextArg.Message, notice.Argument ?? "")) : notice.Error;
        if (known && key == TextKey.FailLocalInUse && !string.IsNullOrWhiteSpace(notice.Argument))
            reason = Text.Get(TextKey.FileHolderKnown, (TextArg.Message, reason), (TextArg.Holder, notice.Argument!));
        return reason;
    }
    public static async Task Notice(Notice notice, PairDef pair, IObservedStore items, TextWriter output, CancellationToken ct, bool hidden = false)
    {
        var path = notice.Path ?? pair.Name;
        var reason = Reason(notice,pair,out var key,out var known);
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
