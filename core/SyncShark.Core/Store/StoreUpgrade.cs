using System.Text.Json;
using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

/// <summary>Moves an older store a version on in the caller's transaction; no synced file on disk or in the cloud changes.</summary>
internal static class StoreUpgrade
{
    // Column positions in the pairs-to-migrate result.
    private const int IdColumn = 0, RulesColumn = 1, PolicyColumn = 2, DoneColumn = 3;
    // Column positions in the pair-definitions result.
    private const int NameColumn = 1, LocalColumn = 2, RemoteColumn = 3, ProviderColumn = 4, ConnectionColumn = 5, SplitRulesColumn = 6;
    internal static void ToVersion3(StoreConnection c, DateTimeOffset now)
    {
        var pairs = c.Rows(SqlKey.PairsToMigrate, r => (Id: r.GetString(IdColumn), Rules: r.GetString(RulesColumn), Policy: r.GetString(PolicyColumn), Done: r.GetBoolean(DoneColumn)));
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

    /// <summary>The settings made from the pair definitions the database kept from before version 5, with the given app setting. Nothing
    /// in the database changes.</summary>
    internal static SettingsFile Definitions(StoreConnection c, bool fixWindowsNames) =>
        c.Rows(SqlKey.PairDefinitions, r => new PairDef(r.GetString(IdColumn), r.GetString(NameColumn), r.GetString(LocalColumn), r.GetString(RemoteColumn),
            r.GetString(ProviderColumn), r.GetString(ConnectionColumn), JsonSerializer.Deserialize<PairRules>(r.GetString(SplitRulesColumn), PairStore.Json) ?? throw new InvalidDataException(r.GetString(IdColumn)), null, null))
        .Aggregate(SettingsFile.Empty with { FixWindowsNames = fixWindowsNames }, (settings, pair) => settings.With(pair.Id, PairStore.Definition(pair)));
}
