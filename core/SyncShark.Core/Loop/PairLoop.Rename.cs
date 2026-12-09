using SyncShark.Core.Act;
using SyncShark.Core.Decide;

namespace SyncShark.Core.Loop;

// Dropbox renames of names Windows cannot use: one transient request, taken by the pair's ordered turn after the feed caught up.
public sealed partial class PairLoop
{
    private sealed record PendingRename(IReadOnlyList<Rename> Renames, TaskCompletionSource<IReadOnlyList<RenameOutcome>?> Done);
    private PendingRename? rename;
    /// <summary>Runs the renames in this pair's next ordered turn, after the feed caught up, through the same checks as a Preview and
    /// <see cref="Actor.RenameAsync"/>; returns each rename's outcome. Null when another request holds the one slot, or when the request
    /// was cancelled or its session ended before the turn took it: nothing was done.</summary>
    public async Task<IReadOnlyList<RenameOutcome>?> RenameAsync(IReadOnlyList<Rename> renames, CancellationToken ct)
    {
        var request = new PendingRename(renames, new(TaskCreationOptions.RunContinuationsAsynchronously));
        if (Interlocked.CompareExchange(ref rename, request, null) != null) return null;
        using var cancelled = ct.Register(() => { if (Interlocked.CompareExchange(ref rename, null, request) == request) request.Done.TrySetResult(null); });
        Signal();
        return await request.Done.Task;
    }
    // The turn takes the one request, if any, and answers it; a request it does not answer is answered as not done.
    private async Task<bool> RunRename(Actor actor, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref rename, null) is not { } asked) return false;
        try { asked.Done.TrySetResult(await Rename(actor, asked.Renames, ct)); }
        finally { asked.Done.TrySetResult(null); }
        return true;
    }
    /// <summary>Asks the loop for a turn, for work it was handed outside its feeds (names notices made due).</summary>
    public void Wake() => Signal();
    // With the automatic setting, each names notice the turn just recorded goes through the same checks and rename as a manual Confirm.
    private async Task FixNames(Actor actor, IReadOnlyCollection<ItemRow> named, CancellationToken ct)
    {
        if (named.Count == 0 || !current.Rules.FixesNames(fixNamesApp?.Invoke() ?? false)) return;
        await Rename(actor, [.. named.Select(n => RenameChecks.Resolve(n.Path, n.LastError, key => db.Pairs.Find(current.Id, key))).OfType<Rename>().DistinctBy(r => PathNames.Key(r.Target))], ct);
    }
    // A request the session did not take is answered as not done when the session ends.
    private void EndRename() => Interlocked.Exchange(ref rename, null)?.Done.TrySetResult(null);
    // The rename checks against the current records, then the Dropbox renames of the targets they keep.
    private async Task<IReadOnlyList<RenameOutcome>> Rename(Actor actor, IReadOnlyList<Rename> renames, CancellationToken ct)
    {
        var checks = RenameChecks.Check(renames, path => db.Pairs.VisibleNotice(current.Id, path), key => db.Pairs.Find(current.Id, key));
        var send = renames.Select((r, i) => (r, i)).Where(x => checks[x.i].Refusal == null).ToArray();
        var sent = await actor.RenameAsync([.. send.Select(x => new Step(Op.RenameRemote, checks[x.i].Target!, PathNames.Folder(x.r.Target) + x.r.NewName))], ct);
        var outcomes = checks.Select(c => c.Refusal ?? RenameOutcome.Unconfirmed).ToArray();
        for (int j = 0; j < send.Length; j++) outcomes[send[j].i] = sent[j];
        return outcomes;
    }
}
