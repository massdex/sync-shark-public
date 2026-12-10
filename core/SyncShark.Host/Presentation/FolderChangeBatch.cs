using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>
/// One Save's folder rows on the wire: the batch a preview and its confirmation send, and the check that a preview answers exactly
/// the rows asked. A confirmation with a notice reason carries each row's previewed outcome, so the host acts only while both still hold.
/// </summary>
public static class FolderChangeBatch
{
    /// <summary>Whether a row carries first-sync choices: a Not synced folder becoming Synced.</summary>
    public static bool OffersChoices(string current, string proposed) => current == FolderStateChange.NotSynced && proposed == FolderStateChange.Synced;

    /// <summary>The batch for a preview (<paramref name="previewed"/> null) or for the confirmation of that preview. Each row is its path,
    /// proposed state and, when it offers them, the first-sync choices.</summary>
    public static SetExclusion Batch(string pair, IEnumerable<(string Path, string State, string? Differs, string? OneSide)> rows, string? notice, IReadOnlyDictionary<string, string>? previewed) =>
        new(pair, rows.Select(r => new FolderStateChange(r.Path, r.State, r.Differs, r.OneSide, notice, previewed == null || notice == null ? null : previewed[r.Path])).ToArray(), previewed == null);

    /// <summary>
    /// The preview's outcome for each asked path, in the order asked. Fails as malformed when the reply is not one row per path, and with
    /// the refusal when the host did not admit a row; each row is checked only when reached, so earlier rows can be shown first.
    /// </summary>
    public static IEnumerable<FolderStateOutcome> Match(IReadOnlyList<FolderStateOutcome>? data, IReadOnlyList<string> paths, string device)
    {
        if (data == null || data.Count != paths.Count) throw new InvalidDataException(ApiResult.Malformed);
        var byPath = data.ToDictionary(r => r.Path, PathNames.Comparer);
        foreach (var path in paths) {
            if (!byPath.TryGetValue(path, out var info)) throw new InvalidDataException(ApiResult.Malformed);
            if (FolderChangeText.Refusal(info.Outcome, device) is {} refused) throw new InvalidDataException(refused);
            yield return info;
        }
    }

    /// <summary>The previewed outcome of each path, which a confirmation with a notice reason carries.</summary>
    public static Dictionary<string, string> Outcomes(IEnumerable<FolderStateOutcome> data) => data.ToDictionary(r => r.Path, r => r.Outcome, PathNames.Comparer);
}
