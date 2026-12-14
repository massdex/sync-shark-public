using SyncShark.Cli.Shared;
#if WINDOWS
using SyncShark.Core.LocalFeed;
#endif
using SyncShark.Core.Store;

namespace SyncShark.Host;

public sealed class Render
{
    internal static (string Path, TextKey State, bool Stale)? Residency(PairDef pair,ItemRow row) {
#if !WINDOWS
        return null; // Residency belongs to Windows Cloud Files roots only.
#else
        var path = PathNames.NormalizeRelative(PathNames.Folder(row.Path) + (row.LocalName ?? PathNames.Name(row.Path)));
        LocalFacts? current; bool stale;
        try { current = LocalStat.Read(Path.Combine(pair.LocalRoot,path)); stale = current?.Size < 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { current = row.Local; stale = true; }
        return current == null || (stale ? row.Local : current) is not {} facts ? null : (path,State(facts),stale);
#endif
    }
    private static TextKey State(LocalFacts facts)
    {
        bool kept = facts.Cloud.HasFlag(LocalFacts.Pinned), pushed = facts.Cloud.HasFlag(LocalFacts.Unpinned);
        if (facts.IsFolder) return pushed ? TextKey.OnlineOnlyPushedFolder : kept ? TextKey.OnlineOnlyKeptFolder : TextKey.OnlineOnlyResident;
        if (LocalFacts.IsOnlineOnlyAttributes(facts.Cloud)) return kept ? TextKey.OnlineOnlyKeepPending : TextKey.OnlineOnlyPointer;
        return pushed ? TextKey.OnlineOnlyFreePending : TextKey.OnlineOnlyResident;
    }

    internal static string Reason(Notice notice,PairDef pair) => Reason(pair,notice.Error,notice.Path,notice.Argument);

    internal static string Reason(PairDef pair,string? error = null,string? path = null,string? argument = null) {
        error ??= pair.LastError ?? nameof(TextKey.PairNotSyncing);
        var known = Enum.TryParse<TextKey>(error, out var key) && key.ToString() == error && Enum.IsDefined(key);
        var reason = known ? Text.Get(key, (TextArg.Path, path ?? pair.Name), (TextArg.Account, pair.ConnectionId),
            (TextArg.Pair, pair.Name), (TextArg.Message, argument ?? "")) : error;
        if (known && key == TextKey.FailLocalInUse && !string.IsNullOrWhiteSpace(argument))
            reason = Text.Get(TextKey.FileHolderKnown, (TextArg.Message, reason), (TextArg.Holder, argument!));
        if (known && key == TextKey.FailNameForbidden && !string.IsNullOrWhiteSpace(argument))
            reason = Text.Get(TextKey.FailNameForbiddenRenamed, (TextArg.Path, argument!));
        return reason;
    }
}
