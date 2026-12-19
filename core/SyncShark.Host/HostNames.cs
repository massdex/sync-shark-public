using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

// Names Windows cannot use: the manual renames a pair's turn runs, and the app setting that renames them by itself.
internal sealed class HostNames(Host host)
{
    /// <summary>Saves the app settings the request names, keeping the others.</summary>
    internal async Task SetAppSettings(HostSettings p, CancellationToken ct)
    {
        var on = p.FixWindowsNames ?? host.FixWindowsNames;
        var store = await host.OpenStore(ct);
        var turnedOn = (await host.List(ct)).Where(pair => !pair.Rules.FixesNames(host.FixWindowsNames) && pair.Rules.FixesNames(on)).ToArray();
        await store.SetFixWindowsNamesAsync(on, ct, turnedOn.Select(pair => pair.Id));
        foreach (var pair in turnedOn) host.Loop(pair.Id)?.Wake();
    }
    /// <summary>Queues the renames for the running pair's next ordered turn; a pair that is not running refuses them.</summary>
    internal Task<IReadOnlyList<RenameOutcome>?> Rename(PairDef pair, IReadOnlyList<Rename> renames, CancellationToken ct) => host.Active(pair).RenameAsync(renames, ct);
}
