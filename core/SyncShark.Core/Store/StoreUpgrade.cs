using System.Text.Json;
using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

/// <summary>Moves a version 2 store to version 3 in the caller's transaction; nothing on disk or in the cloud changes.</summary>
internal static class StoreUpgrade
{
    internal static void ToVersion3(StoreConnection c, DateTimeOffset now)
    {
        var pairs = c.Rows(SqlKey.PairsToMigrate, r => (Id: r.GetString(0), Rules: r.GetString(1), Policy: r.GetString(2), Done: r.GetInt64(3) != 0));
        foreach (var pair in pairs)
        {
            var rules = JsonSerializer.Deserialize<PairRules>(pair.Rules, PairStore.Json) ?? throw new InvalidDataException(pair.Id);
            // Old {side, path} rules read as Not synced; one record per key, first spelling wins.
            var exclusions = rules.Exclusions.DistinctBy(e => PathNames.Key(e.Path)).Select(e => new Exclusion(e.Path, Kept.Both, now)).ToArray();
            var first = pair.Done ? rules.FirstSyncs : [.. rules.FirstSyncs, new FirstSyncRange("",
                EnumNames.TryExact<FirstRunPolicy>(pair.Policy, out var policy) ? policy : throw new InvalidDataException(pair.Id), OneSidePolicy.RespectDeletes)];
            c.Exec(SqlKey.SetRules, ("p", pair.Id), ("v", JsonSerializer.Serialize(rules with { Exclusions = exclusions, FirstSyncs = first }, PairStore.Json)));
            foreach (var rule in exclusions) BaseStore.ClearBase(c, pair.Id, PathNames.Key(rule.Path), true);
        }
        c.Exec(SqlKey.DropFirstSyncColumns);
    }
}
