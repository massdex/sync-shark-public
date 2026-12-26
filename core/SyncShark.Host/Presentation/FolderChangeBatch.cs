using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>
/// One Save's folder rows on the wire: the batch a preview and its confirmation send, and the check that a preview answers exactly
/// the rows asked. A confirmation with a notice reason carries each row's previewed outcome, so the host acts only while both still hold.
/// </summary>
public static class FolderChangeBatch
{
    /// <summary>Whether a row carries first-sync choices: a folder stored as Not synced becoming Synced. One kept on one side has none, also when a copy appeared on its other side.</summary>
    public static bool OffersChoices(string stored, string proposed) => stored == FolderStateChange.NotSynced && proposed == FolderStateChange.Synced;

    /// <summary>The batch for a preview (<paramref name="previewed"/> null) or for the confirmation of that preview. Each row is its path,
    /// proposed state and, when it offers them, the first-sync choices.</summary>
    public static SetExclusion Batch(string pair, IEnumerable<(string Path, string State, string? Differs, string? OneSide)> rows, string? notice, IReadOnlyDictionary<string, string>? previewed) =>
        new(pair, rows.Select(r => new FolderStateChange(r.Path, r.State, r.Differs, r.OneSide, notice, previewed == null ? null : previewed[r.Path])).ToArray(), previewed == null);

    /// <summary>
    /// The preview's outcome for each asked path, in the order asked. Fails as malformed when the reply is not one row per path, and with
    /// the refusal when the host did not admit a row; each row is checked only when reached, so earlier rows can be shown first.
    /// </summary>
    public static IEnumerable<FolderStateOutcome> Match(IReadOnlyList<FolderStateOutcome>? data, IReadOnlyList<string> paths, string device)
        => Match(data, paths.Select(path => new FolderStateChange(path)).ToArray(), device);

    /// <summary>Matches the exact request; a proposed state must be the state answered and reachable in that row.</summary>
    public static IEnumerable<FolderStateOutcome> Match(IReadOnlyList<FolderStateOutcome>? data, IReadOnlyList<FolderStateChange> rows, string device)
    {
        if (data == null || data.Count != rows.Count) throw FolderChangeText.Unusable(ApiResult.Malformed);
        var byPath = data.ToDictionary(r => r.Path, PathNames.Comparer);
        foreach (var row in rows) {
            if (!byPath.TryGetValue(row.Path, out var info)) throw FolderChangeText.Unusable(ApiResult.Malformed);
            if (FolderChangeText.Refusal(info.Outcome, device) is {} refused) throw new InvalidDataException(refused);
            if (row.State is {} state && (info.State != state || !info.Reachable.Contains(state))) throw FolderChangeText.Unusable(ApiResult.Stale);
            yield return info;
        }
    }

    /// <summary>The previewed outcome of each path, which a confirmation with a notice reason carries.</summary>
    public static Dictionary<string, string> Outcomes(IEnumerable<FolderStateOutcome> data) => data.ToDictionary(r => r.Path, r => r.Outcome, PathNames.Comparer);
}
