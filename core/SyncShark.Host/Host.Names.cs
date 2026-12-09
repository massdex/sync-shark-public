using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;

namespace SyncShark.Host;

// Names Windows cannot use: the manual renames a pair's turn runs, and the app setting that renames them by itself.
public sealed partial class Host
{
    // The Desktop kept the app fix-names choice in this file, under the local app data folder, before the host saved it.
    private const string DesktopFolder = "SyncSharkDesktop", DesktopFixNamesFile = "fix-windows-names.txt";
    private string? desktopFixNames;
    /// <summary>The app settings the store's settings file holds; the defaults while there is no store, none before the host has started.</summary>
    internal AppSettings? AppSettings => started ? new(FixWindowsNames) : null;
    /// <summary>The app setting: rename names Windows cannot use in Dropbox by itself.</summary>
    internal bool FixWindowsNames => Store?.FixWindowsNames == true;
    // The Desktop's old fix-names file, when present, holds the latest choice the Desktop made: it is taken once at start, as a save of its
    // value, then it goes. A file that cannot be read or removed is tried again at the next start.
    private async Task ImportDesktopFixNames(CancellationToken ct)
    {
        if (desktopFixNames is not {} file || !File.Exists(file)) return;
        try {
            if (bool.TryParse(await File.ReadAllTextAsync(file, ct), out var on)) await SaveAppSettings(on, ct);
            File.Delete(file);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    /// <summary>Saves the app settings the request names, keeping the others.</summary>
    internal Task SetAppSettings(HostSettings p, CancellationToken ct) => SaveAppSettings(p.FixWindowsNames ?? FixWindowsNames, ct);
    // Makes due the names notices of every pair the change turns automatic renaming on for (by each pair's own rule), saves the setting,
    // then wakes those pairs. A failed save keeps the setting as it was: the notices it made due are decided again with the old value,
    // which changes nothing.
    private async Task SaveAppSettings(bool on, CancellationToken ct)
    {
        var store = await OpenStore(ct);
        var turnedOn = (await List(ct)).Where(pair => !pair.Rules.FixesNames(FixWindowsNames) && pair.Rules.FixesNames(on)).ToArray();
        foreach (var pair in turnedOn) await store.Pairs.NameNoticesDueAsync(pair.Id, ct);
        await store.SetFixWindowsNamesAsync(on, ct);
        foreach (var pair in turnedOn) members.GetValueOrDefault(pair.Id)?.Loop.Wake();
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
