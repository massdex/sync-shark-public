using SyncShark.Core.Contracts;

namespace SyncShark.Core.Decide;

/// <summary>Chooses a step from the observed sides and their common base without I/O.</summary>
public static class Decider
{
    /// <summary>The one next step for an item; NeedHash or NeedDeletion asks for a fact and is decided again with it.</summary>
    public static Step For(DecideInput input)
    {
        var row = input.Row;
        var (local, remote, saved) = (row.Local, row.Remote, row.Base);
        // A row owned by a pending range takes the first dispatch line that matches, in order.
        if (local is null && remote is null) return new(Op.Record, row);
        // The choices of a range decide what its scan found different, which has no record. What changes in an item with one is an ordinary change.
        if (saved is not null) input = input with { First = null };
        else if (input.First is { OneSide: OneSidePolicy.CopyOnly } copy) return FirstSync.CopyOnly(input, copy, local, remote);
        if (saved is null)
        {
            if (local is null) return input.First is { OneSide: OneSidePolicy.MatchExactly, Differs: FirstRunPolicy.LocalWins } ? new(Op.DeleteRemote, row) : FromRemote(input);
            if (remote is null) return input.First is { OneSide: OneSidePolicy.MatchExactly, Differs: FirstRunPolicy.DropboxWins } ? new(Op.DeleteLocal, row) : FirstSync.LocalOnly(input, local);
            return CompareBoth(input, local, remote);
        }
        if (local is null)
            return RemoteChanged(remote!, saved) || (saved.RemoteId is not null && remote!.Id != saved.RemoteId)
                ? FromRemote(input) : new(Op.DeleteRemote, row);
        if (remote is null)
        {
            if (saved.LocalFileId is not null && saved.LocalFileId != local.FileId && !LocalFacts.IsPointer(local))
                return FromLocal(row);
            var changed = LocalChanged(local, saved, input.LocalHash);
            // Before recycling a standalone file, verify even a matching PC stamp against the saved hash.
            if (changed == false && !local.IsFolder && saved.RemoteHash is not null && input.LocalHash is null)
                return new(Op.NeedHash, row);
            return changed switch { null => new(Op.NeedHash, row), true => FromLocal(row), false => new(Op.DeleteLocal, row) };
        }
        var missed = saved.Missed && !local.IsFolder && !remote.IsFolder;
        if (missed && string.IsNullOrEmpty(remote.Hash))
            return new(Op.Fail, row, Note: nameof(TextKey.FailRemoteUnreadable));
        var localChanged = LocalChanged(local, saved, input.LocalHash);
        if (localChanged is null) return new(Op.NeedHash, row);
        var remoteChanged = RemoteChanged(remote, saved);
        // An edit can keep the size and put the old time back, so a file that the first scan missed is read once before it counts as unchanged.
        if (!localChanged.Value && !remoteChanged) return missed && input.LocalHash is null ? new(Op.NeedHash, row) : Spelling(input, unchanged: true);
        var both = localChanged.Value && remoteChanged;
        var step = missed || both ? CompareBoth(input, local, remote, missed) : localChanged.Value ? FromLocal(row) : FromRemote(input);
        if (missed) return step; // A scan that missed the file leaves no side to name.
        var edited = !saved.IsFolder && !local.IsFolder && !remote.IsFolder;
        return step with
        {
            Reason = both ? edited ? TextKey.ReasonEditedBoth : TextKey.ReasonChangedBoth
                : localChanged.Value ? edited ? TextKey.ReasonEditedLocal : TextKey.ReasonChangedLocal
                : edited ? TextKey.ReasonEditedRemote : TextKey.ReasonChangedRemote
        };
    }

    /// <summary>Mirrors a matched move only while the other side holds the original and its destination is free.</summary>
    public static (Step? Move, string? Note) ForMove(ItemRow from, ItemRow to, Side movedOn, bool movedTwice)
    {
        if (movedTwice) return (null, SavedNotice.Of(nameof(TextKey.InfoMovedTwice), from.Path));
        if (from.Base is not { } saved) return (null, null);
        var localMove = movedOn == Side.Local;
        if (localMove ? from.Remote is null : from.Local is null) return (null, SavedNotice.Of(nameof(TextKey.InfoMoveDeleted), from.Path));
        if (localMove ? saved.RemoteId is not null && from.Remote!.Id != saved.RemoteId
            : saved.LocalFileId is not null && from.Local!.FileId != saved.LocalFileId) return (null, null);
        var changed = localMove
            ? RemoteChanged(from.Remote!, saved)
            : LocalChanged(from.Local!, saved, null) != false;
        if (changed) return (null, SavedNotice.Of(nameof(TextKey.InfoMoveEdited), from.Path));
        if (localMove ? to.Remote is not null : to.Local is not null) return (null, null);
        return (new(localMove ? Op.MoveRemote : Op.MoveLocal, from, to.Path, Other: to), null);
    }

    internal static Step FromLocal(ItemRow row, string? note = null) => new(row.Remote is {} remote && remote.IsFolder != row.Local!.IsFolder ? Op.DeleteRemote : row.Local!.IsFolder ? Op.CreateRemoteFolder : Op.Upload, row, Note: note);
    internal static Step FromRemote(DecideInput input, string? note = null)
    {
        var row = input.Row;
        var op = row.Remote!.IsFolder ? (row.Local is { IsFolder: false } ? Op.DeleteLocal : Op.CreateLocalFolder)
            : input.WantOnline == true && (row.Local is null || LocalFacts.IsPointer(row.Local)) ? Op.PlaceOnline : Op.Download;
        return new(op, row, Note: note);
    }

    internal static bool? LocalChanged(LocalFacts local, BaseFacts saved, string? hash)
    {
        if (local.IsFolder != saved.IsFolder) return true;
        if (local.IsFolder) return false;
        if (local.Size != saved.LocalSize) return true;
        if (hash is not null) return hash != saved.RemoteHash;
        return local.FileId == saved.LocalFileId && local.MtimeTicks == saved.LocalMtimeTicks ? false : null;
    }

    internal static bool RemoteChanged(RemoteFacts remote, BaseFacts saved) => remote.IsFolder != saved.IsFolder ||
        (!remote.IsFolder && remote.Hash != saved.RemoteHash);

    private static Step CompareBoth(DecideInput input, LocalFacts local, RemoteFacts remote, bool missed = false)
    {
        var row = input.Row;
        if (local.IsFolder && remote.IsFolder) return Spelling(input);
        if (!local.IsFolder && !remote.IsFolder && Same(input, local, remote) is var same && same != false)
            return same == null ? new(Op.NeedHash, row) : Spelling(input);
        if (missed)
            return new(Op.Fail, row, Note: nameof(TextKey.FailChooseVersion));
        if (input.First?.Differs == FirstRunPolicy.LocalWins) return FromLocal(row);
        if (input.First?.Differs == FirstRunPolicy.DropboxWins) return FromRemote(input);
        return Order(input, local, remote, input.Clock?.Offset ?? TimeSpan.Zero) switch
        {
            TimeOrder.LeftNewer => FromLocal(row, nameof(TextKey.InfoNewestPcWon)),
            TimeOrder.RightNewer => FromRemote(input, nameof(TextKey.InfoNewestRemoteWon)),
            // Every device sees the same Dropbox version, so all end with it and none uploads its own over another's.
            _ => FromRemote(input, nameof(TextKey.InfoTieRemoteWon))
        };
    }

    // Each time is held against now by its own clock; the difference then brings this device's time closer to Dropbox's clock.
    private static TimeOrder Order(DecideInput input, LocalFacts local, RemoteFacts remote, TimeSpan difference = default)
    {
        var modified = new DateTimeOffset(local.MtimeTicks, TimeSpan.Zero);
        return remote.IsFolder || TimeRules.Unreliable(modified, input.Now) ? TimeOrder.Unreliable
            : TimeRules.Compare(modified + difference, DateTimeOffset.FromUnixTimeSeconds(remote.Modified), input.Now + difference);
    }

    // Without a base, first sync may accept an unread file by size and whole second, as both sides show them.
    internal static bool? Same(DecideInput input, LocalFacts local, RemoteFacts remote)
    {
        if (local.Size != remote.Size) return false;
        if (input.LocalHash is { } hash) return hash == remote.Hash;
        return input.First is not null && Order(input, local, remote) == TimeOrder.Equal ? true : null;
    }

    internal static Step Spelling(DecideInput input, bool unchanged = false)
    {
        var row = input.Row;
        if (row.Base is null || row.LocalName is not { } local || row.RemoteName is not { } remote) return new(Op.Record, row);
        if (local == remote)
        {
            if (unchanged && row.Local is { IsFolder: false } file && row.Remote!.Id == row.Base.RemoteId && row.Remote.Rev == row.Base.RemoteRev)
            {
                var pointer = LocalFacts.IsPointer(file);
                if (input.WantOnline is bool wanted && pointer != wanted) return new(pointer ? Op.Download : Op.Release, row);
            }
            return new(Op.Record, row);
        }
        var leaf = PathNames.Name(row.Path);
        if (remote == leaf || PathNames.Same(PathNames.CaseHopOf(remote, input.CaseRenameSuffix), leaf))
            return new(Op.RenameCaseRemote, row, PathNames.Folder(row.Path) + local);
        if (local == leaf) return new(Op.RenameCaseLocal, row, PathNames.Folder(row.Path) + remote);
        return new(Op.Record, row, Note: nameof(TextKey.InfoCapitalsDiffer));
    }
}
