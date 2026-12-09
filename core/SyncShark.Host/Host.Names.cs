namespace SyncShark.Host;

// Names Windows cannot use: the manual renames a pair's turn runs, and the app setting that renames them by itself.
public sealed partial class Host
{
    private volatile bool fixWindowsNames;
    /// <summary>The app setting the Desktop sends: rename names Windows cannot use in Dropbox by itself. Off until a Desktop sends it.</summary>
    internal bool FixWindowsNames => fixWindowsNames;
    /// <summary>Takes the app setting; every pair it turns on by its rule has its names notices made due, then its loop woken.</summary>
    internal async Task SetFixWindowsNames(bool value, CancellationToken ct)
    {
        var was = fixWindowsNames; fixWindowsNames = value;
        foreach (var pair in await List(ct)) if (!pair.Rules.FixesNames(was) && pair.Rules.FixesNames(value)) await NameNoticesDue(pair, ct);
    }
    /// <summary>Makes the pair's names notices due and wakes its loop, so the automatic rename sees them in its next turn.</summary>
    internal async Task NameNoticesDue(PairDef pair, CancellationToken ct)
    {
        await Store!.Pairs.NameNoticesDueAsync(pair.Id, ct);
        members.GetValueOrDefault(pair.Id)?.Loop.Wake();
    }
    /// <summary>Queues the renames for the running pair's next ordered turn; a pair that is not running refuses them.</summary>
    internal Task<IReadOnlyList<RenameOutcome>?> Rename(PairDef pair, IReadOnlyList<Rename> renames, CancellationToken ct) => Active(pair).Loop.RenameAsync(renames, ct);
}
