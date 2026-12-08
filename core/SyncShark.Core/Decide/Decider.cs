using SyncShark.Core.Contracts;

namespace SyncShark.Core.Decide;

/// <summary>Chooses a step from the observed sides and their common base without I/O.</summary>
public static class Decider
{
    public static Step For(DecideInput input)
    {
        var row = input.Row;
        var (local, remote, saved) = (row.Local, row.Remote, row.Base);
        if (local is null && remote is null) return new(Op.Record, row);
        if (saved is null)
        {
            if (local is null) return FromRemote(input);
            if (remote is null) return FirstSync.LocalOnly(input, local);
            return CompareBoth(input, local, remote);
        }
        if (local is null)
            return RemoteChanged(remote!, saved) || (saved.RemoteId is not null && remote!.Id != saved.RemoteId)
                ? FromRemote(input) : new(Op.DeleteRemote, row);
        if (remote is null)
        {
            if (saved.LocalFileId is not null && saved.LocalFileId != local.FileId && !IsPointer(local))
                return FromLocal(row);
            var changed = LocalChanged(local, saved, input.LocalHash);
            // Before recycling a standalone file, verify even a matching PC stamp against the saved hash.
            if (changed == false && !local.IsFolder && saved.RemoteHash is not null)
                changed = input.LocalHash is null ? null : input.LocalHash != saved.RemoteHash;
            return changed switch { null => new(Op.NeedHash, row), true => FromLocal(row), false => new(Op.DeleteLocal, row) };
        }
        var localChanged = LocalChanged(local, saved, input.LocalHash);
        if (localChanged is null) return new(Op.NeedHash, row);
        var remoteChanged = RemoteChanged(remote, saved);
        if (localChanged.Value == remoteChanged)
            return localChanged.Value ? CompareBoth(input, local, remote) : Spelling(input, unchanged: true);
        return localChanged.Value ? FromLocal(row) : FromRemote(input);
    }

    public static (Step? Move, string? Note) ForMove(ItemRow from, ItemRow to, Side movedOn, bool movedTwice) =>
        MoveRule.For(from, to, movedOn, movedTwice);

    internal static Step FromLocal(ItemRow row, string? note = null) => new(row.Remote is {} remote && remote.IsFolder != row.Local!.IsFolder ? Op.DeleteRemote : row.Local!.IsFolder ? Op.CreateRemoteFolder : Op.Upload, row, Note: note);
    private static Step FromRemote(DecideInput input, string? note = null)
    {
        var row = input.Row;
        var op = row.Remote!.IsFolder ? (row.Local is { IsFolder: false } ? Op.DeleteLocal : Op.CreateLocalFolder)
            : input.WantOnline && (row.Local is null || IsPointer(row.Local)) ? Op.PlaceOnline : Op.Download;
        return new(op, row, Note: note);
    }

    private static bool IsPointer(LocalFacts local) => !local.IsFolder && LocalFacts.IsOnlineOnlyAttributes(local.Cloud);

    internal static bool? LocalChanged(LocalFacts local, BaseFacts saved, string? hash)
    {
        if (local.IsFolder != saved.IsFolder) return true;
        if (local.IsFolder) return false;
        if (local.Size != saved.LocalSize) return true;
        if (local.FileId == saved.LocalFileId && local.MtimeTicks == saved.LocalMtimeTicks) return false;
        return hash is null ? null : hash != saved.RemoteHash;
    }

    internal static bool RemoteChanged(RemoteFacts remote, BaseFacts saved) => remote.IsFolder != saved.IsFolder ||
        (!remote.IsFolder && remote.Hash != saved.RemoteHash);

    private static Step CompareBoth(DecideInput input, LocalFacts local, RemoteFacts remote)
    {
        var row = input.Row;
        if (local.IsFolder && remote.IsFolder) return Spelling(input);
        var first = input.FirstSync && row.Base is null;
        var order = remote.IsFolder ? TimeOrder.Unreliable : TimeRules.Compare(new DateTimeOffset(local.MtimeTicks, TimeSpan.Zero), DateTimeOffset.FromUnixTimeSeconds(remote.Modified), input.Now);
        if (!local.IsFolder && !remote.IsFolder && local.Size == remote.Size)
        {
            if (first && order == TimeOrder.Equal) return Spelling(input);
            if (input.LocalHash is null) return new(Op.NeedHash, row);
            if (input.LocalHash == remote.Hash) return Spelling(input);
        }
        if (first && input.Policy == FirstRunPolicy.LocalWins) return FromLocal(row);
        if (first && input.Policy == FirstRunPolicy.DropboxWins) return FromRemote(input);
        return order switch
        {
            TimeOrder.LeftNewer => FromLocal(row, nameof(TextKey.InfoNewestPcWon)),
            TimeOrder.RightNewer => FromRemote(input, nameof(TextKey.InfoNewestRemoteWon)),
            _ => FromLocal(row, nameof(TextKey.InfoTiePcWon))
        };
    }

    private static Step Spelling(DecideInput input, bool unchanged = false)
    {
        var row = input.Row;
        if (row.Base is null || row.LocalName is not { } local || row.RemoteName is not { } remote) return new(Op.Record, row);
        if (local == remote)
        {
            if (unchanged && row.Local is { IsFolder: false } file && row.Remote!.Id == row.Base.RemoteId && row.Remote.Rev == row.Base.RemoteRev)
            {
                var pointer = IsPointer(file);
                if (pointer != input.WantOnline) return new(pointer ? Op.Download : Op.Release, row);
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
