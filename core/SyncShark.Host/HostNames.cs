using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

// Names Windows cannot use: the manual renames a pair's turn runs, and the app setting that renames them by itself.
internal sealed class HostNames(Host host)
{
    // The Desktop kept the app fix-names choice in this file, under the local app data folder, before the host saved it.
    internal const string DesktopFolder = "SyncSharkDesktop", DesktopFixNamesFile = "fix-windows-names.txt";
    internal string? desktopFixNames;
    // The Desktop's old fix-names file, when present, holds the latest choice the Desktop made: it is taken once at start, as a save of its
    // value, then it goes. A file that cannot be read or removed is tried again at the next start.
    internal async Task ImportDesktopFixNames(CancellationToken ct)
    {
        if (desktopFixNames is not {} file) return;
        try {
            if (bool.TryParse(await host.LocalFiles.ReadDesktopFixNamesAsync(file, ct), out var on) && await SetAppSettings(new(on), ct))
                host.LocalFiles.DeleteDesktopFixNames(file);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { new Host.DiagnosticLog().Line(RunLog.FailureTag(e)); }
    }
    /// <summary>Saves the app settings the request names, keeping the others.</summary>
    internal async Task<bool> SetAppSettings(HostSettings p, CancellationToken ct)
    {
        var on = p.FixWindowsNames ?? host.FixWindowsNames;
        var store = await host.OpenStore(ct);
        var turnedOn = (await host.List(ct)).Where(pair => !pair.Rules.FixesNames(host.FixWindowsNames) && pair.Rules.FixesNames(on)).ToArray();
        foreach (var pair in turnedOn) await store.Pairs.NameNoticesDueAsync(pair.Id, ct);
        var durable = await store.SetFixWindowsNamesAsync(on, ct);
        foreach (var pair in turnedOn) host.Loop(pair.Id)?.Wake();
        return durable;
    }
    /// <summary>Makes the pair's names notices due and wakes its loop, so the automatic rename sees them in its next turn.</summary>
    internal async Task NameNoticesDue(PairDef pair, CancellationToken ct)
    {
        await host.Store!.Pairs.NameNoticesDueAsync(pair.Id, ct);
        host.Loop(pair.Id)?.Wake();
    }
    /// <summary>Queues the renames for the running pair's next ordered turn; a pair that is not running refuses them.</summary>
    internal Task<IReadOnlyList<RenameOutcome>?> Rename(PairDef pair, IReadOnlyList<Rename> renames, CancellationToken ct) => host.Active(pair).RenameAsync(renames, ct);
}
