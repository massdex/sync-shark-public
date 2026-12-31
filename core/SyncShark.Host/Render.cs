using SyncShark.Cli.Shared;
#if WINDOWS
using SyncShark.Core.LocalFeed;
#endif
using SyncShark.Core.Store;
using SyncShark.Host.Presentation;

namespace SyncShark.Host;

internal static class Render
{
    internal static (string Path, TextKey State, bool Stale)? Residency(PairDef pair,ItemRow row) {
#if !WINDOWS
        return null; // Residency belongs to Windows Cloud Files roots only.
#else
        var path = PathNames.Folder(row.Path) + (row.LocalName ?? PathNames.Name(row.Path));
        LocalFacts? current;
        bool stale;
        try {
            current = LocalStat.Read(pair,path).Facts;
            stale = current?.Size < 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
            current = row.Local;
            stale = true;
        }
        return current == null || (stale ? row.Local : current) is not {} facts ? null : (path,State(facts),stale);
#endif
    }
#if WINDOWS
    /// <summary>The path itself or the files in it that the online-only list names: online-only, or marked to free their space.</summary>
    internal static async IAsyncEnumerable<string> OnlineOnlyFiles(Db store, PairDef pair, string path, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var key = PathNames.Key(path);
        if (store.Pairs.Find(pair.Id, key) is { Local: { IsFolder: false } file } root)
        {
            if (LocalFacts.IsOnlineOnlyAttributes(file.Cloud) || file.Cloud.HasFlag(LocalFacts.Unpinned)) yield return root.Path;
            yield break;
        }
        await foreach (var row in store.Observed.OnlineOnlyListAsync(pair.Id, ct, PathNames.DescendantBounds(key).Low))
        {
            if (!PathNames.IsUnderKey(row.Key, key)) yield break; // The list is in key order.
            if (row.Local is { IsFolder: false }) yield return row.Path;
        }
    }
#endif
    private static TextKey State(LocalFacts facts)
    {
        bool kept = facts.Cloud.HasFlag(LocalFacts.Pinned), pushed = facts.Cloud.HasFlag(LocalFacts.Unpinned);
        if (facts.IsFolder) return pushed ? TextKey.OnlineOnlyPushedFolder : kept ? TextKey.OnlineOnlyKeptFolder : TextKey.OnlineOnlyResident;
        if (LocalFacts.IsOnlineOnlyAttributes(facts.Cloud)) return kept ? TextKey.OnlineOnlyKeepPending : TextKey.OnlineOnlyPointer;
        return pushed ? TextKey.OnlineOnlyFreePending : TextKey.OnlineOnlyResident;
    }

    /// <summary>Whether a names notice is about several items of one name in Google Drive: only its detail names its own path.</summary>
    internal static bool SharedName(string? error,string? path,string? argument) => error == nameof(TextKey.FailNameForbidden) && argument != null && argument == path;

    internal static string Reason(Notice notice,PairDef pair) => Reason(pair,notice.Error,notice.Path,notice.Argument);

    internal static string Reason(PairDef pair,string? error = null,string? path = null,string? argument = null,bool? twin = null) {
        error ??= pair.LastError ?? nameof(TextKey.PairNotSyncing);
        var known = EnumNames.TryExact<TextKey>(error, out var key);
        if (known && key == TextKey.FailLocalUnreadable && argument == nameof(TextKey.RootLocalNoWatchLeft)) key = TextKey.FolderNotWatched;
        if (known && ClientText.Service(pair) == ClientKey.GoogleDrive && key switch {
            TextKey.InfoNewestRemoteWon => ClientKey.DriveNewestRemoteWon, TextKey.InfoTieRemoteWon => ClientKey.DriveTieRemoteWon,
            TextKey.InfoAppearedOnPc => ClientKey.DriveAppearedOnPc, TextKey.InfoAppearedInDropbox => ClientKey.DriveAppearedInDrive,
            TextKey.FailChooseVersion => ClientKey.DriveChooseVersion,
            _ => (ClientKey?)null } is {} drive)
            return ClientText.Format(drive, DeviceWords.Device, DeviceWords.Bin, path ?? pair.Name);
        var reason = known ? Text.Get(key, (TextArg.Path, (key == TextKey.FailDropboxNameRejected ? argument : null) ?? path ?? pair.Name), (TextArg.Account, pair.ConnectionId),
            (TextArg.Pair, pair.Name), (TextArg.Message, argument ?? "")) : error;
        if (known && key == TextKey.FailLocalInUse && !string.IsNullOrWhiteSpace(argument))
            reason = Text.Get(TextKey.FileHolderKnown, (TextArg.Message, reason), (TextArg.Holder, argument!));
        if (twin ?? SharedName(error,path,argument)) return Text.Get(TextKey.DriveNameShared);
        // Any character can stand in a Drive name, so the notice shows the name itself, not the spelling it is stored under.
        if (known && key == TextKey.FailNameForbidden && Dropbox.Connections.IsGoogle(pair.ConnectionId) && PathNames.Name(argument ?? path ?? "") is { Length: > 0 } leaf)
            return ClientText.Format(ClientKey.HomeLine, RelativePaths.IsRespelled(leaf) ? RelativePaths.RealName(leaf) : leaf, reason);
        // A respelled name can also come from a rename on this device, so its notice does not say where the item was renamed.
        if (known && key == TextKey.FailNameForbidden && !string.IsNullOrWhiteSpace(argument) && !RelativePaths.IsRespelled(argument))
            reason = Text.Get(TextKey.FailNameForbiddenRenamed, (TextArg.Path, argument));
        return reason;
    }
}
