using SyncShark.Cli.Shared.Api;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

/// <summary>Both steps of a Save of folder states in one call, for a check that needs no command between them.</summary>
internal static class FolderSaves
{
    internal static async Task<FolderStates> SaveFolders(this FolderStatesSave save, PairDef pair, IReadOnlyList<FolderStateChange> changes, bool preview,
        CancellationToken ct, IReadOnlyDictionary<string, string[]>? siblings = null)
    {
        var (rows, children) = await save.Prepare(pair, changes, preview, siblings, ct);
        return await save.Save(pair, rows, children, preview, ct);
    }
}
