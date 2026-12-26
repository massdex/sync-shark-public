using SyncShark.Core.Contracts;

namespace SyncShark.Core.Decide;

/// <summary>The first-sync lines that need more than the side facts: a PC-only item under Respect deletes, and a one-sided Sync again.</summary>
internal static class FirstSync
{
    // Respect deletes: Dropbox deleted-file history proves the PC copy was deleted later.
    internal static Step LocalOnly(DecideInput input, LocalFacts local)
    {
        var row = input.Row;
        if (input.First is not { OneSide: OneSidePolicy.RespectDeletes } range || !input.IsDeletedName) return Decider.FromLocal(row);
        var whole = range.Path.Length == 0;
        if (!whole && range.Since is null) return Decider.FromLocal(row);
        // only a whole-pair first sync recycles a PC folder that Dropbox shows deleted.
        if (local.IsFolder) return !whole || SavedNotice.Read(row.LastError).Reason == nameof(TextKey.InfoFolderKept) ? Decider.FromLocal(row) : new(Op.DeleteLocal, row);
        var modified = new DateTimeOffset(local.MtimeTicks, TimeSpan.Zero);
        if (!TimeRules.Unreliable(modified, input.Now) && input.Clock is not null)
        {
            if (input.Deletion is null) return new(Op.NeedDeletion, row);
            // Deleted, and nothing about when or what: Dropbox does not give this history.
            if (input.Deletion is { IsDeleted: true, DeletedAt: null, LastHash: null }) return Decider.FromLocal(row, nameof(TextKey.InfoHistoryUnread));
            if (input.Deletion is { IsDeleted: true, DeletedAt: { } deleted, LastHash: { } hash } &&
                TimeRules.DefinitelyDeletedLater(modified, deleted, input.Clock) &&
                (range.Since is not { } since || TimeRules.DefinitelyDeletedLater(since, deleted, input.Clock)))
            {
                if (input.LocalHash is null) return new(Op.NeedHash, row);
                if (input.LocalHash == hash) return new(Op.DeleteLocal, row);
            }
        }
        return Decider.FromLocal(row);
    }

    // CopyOnly: copy from the kept side into empty places; an equal copy is recorded; anything else keeps both copies.
    internal static Step CopyOnly(DecideInput input, FirstSyncRange range, LocalFacts? local, RemoteFacts? remote)
    {
        var row = input.Row;
        var fromPc = range.Differs != FirstRunPolicy.DropboxWins;
        if (fromPc ? local != null && remote == null : remote != null && local == null)
            return fromPc ? Decider.FromLocal(row) : Decider.FromRemote(input);
        if (local != null && remote != null && local.IsFolder == remote.IsFolder)
        {
            if (local.IsFolder) return Decider.Spelling(input);
            var same = Decider.Same(input, local, remote);
            if (same != false) return same == null ? new(Op.NeedHash, row) : Decider.Spelling(input);
        }
        return new(Op.Fail, row, Note: nameof(TextKey.FailBothCopiesKept));
    }
}
