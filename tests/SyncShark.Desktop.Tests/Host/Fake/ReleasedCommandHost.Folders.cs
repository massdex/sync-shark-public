using SyncShark.Core.Contracts;
using PairDef = SyncShark.Core.Contracts.PairDef;

namespace Massdex.SyncShark.Desktop.Host.Fake;

public sealed partial class ReleasedCommandHost
{
    // A pair that is being created or repointed has no stored items yet.
    private static FolderStates Scope(PairDef pair, FolderStateChange[]? rows) => HostRules.Folders(pair, rows ?? [], _ => null, Names);

    private static IReadOnlyList<string> Names(string folder) => SampleChildren(folder).Select(child => child.Name).ToArray();

    private ApiResult FolderBatch(SetExclusion batch)
    {
        var info = pairs[batch.Id];
        var saved = HostRules.Folders(info.Definition, batch.Rows, path => Stored(info.Definition, path), Names);
        if (!batch.Preview)
        {
            Put(info with { Definition = info.Definition with { Rules = saved.Rules } });
            Items(batch.Id).RemoveAll(n => n.Item.Appeared() && batch.Rows.Any(r => r.State != null && PathNames.Same(r.Path, n.Item.Path)));
        }

        // A notice Save replies as the host does: Preview with its outcome rows, Confirm with a count per outcome word.
        if (batch.Rows.Any(r => r.Notice != null))
        {
            return new(ApiResult.Ok, batch.Preview ? new Page<FolderStateOutcome>(saved.Rows, null)
                : new NoticeActionResult(new Dictionary<string, long> { [NoticeActionResult.Done] = saved.Rows.Count }, null));
        }

        return new(ApiResult.Ok, saved);
    }

    // Every folder is on both sides, except that a one-side folder left the other side unless a notice says something appeared there.
    private ItemRow Stored(PairDef pair, string path)
    {
        var kept = pair.Rules.Exclusions.FirstOrDefault(rule => PathNames.Same(rule.Path, path))?.Kept;
        var appeared = Items(pair.Id).Any(n => n.Item.Path == path && n.Item.Appeared());
        var name = PathNames.Name(path);
        var local = kept == Kept.Remote && !appeared ? null : new LocalFacts(true, 1, 0, 0);
        var remote = kept == Kept.Local && !appeared ? null : new RemoteFacts(true, "id:sample", null, null, 0, 0);
        return new(PathNames.Key(path), path, local == null ? null : name, remote == null ? null : name, local, remote, null, 0, null);
    }
}
