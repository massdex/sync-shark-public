using System.Text.Json.Nodes;

namespace SyncShark.Cases.Export;

/// <summary>One serialization of the case contract shapes, shared by the case export and every vector, so a consumer can replay inputs.</summary>
internal static class ContractJson
{
    public static JsonObject Row(ItemRow row) => new()
    {
        ["key"] = Json.Text(row.Key),
        ["path"] = Json.Text(row.Path),
        ["local_name"] = Json.Text(row.LocalName),
        ["remote_name"] = Json.Text(row.RemoteName),
        ["local"] = row.Local is { } local ? Local(local) : null,
        ["remote"] = row.Remote is { } remote ? Remote(remote) : null,
        ["base"] = row.Base is { } @base ? Base(@base) : null,
        ["tries"] = Json.Ticks(row.Tries),
        ["last_error"] = Json.Text(row.LastError),
    };

    public static JsonObject Local(LocalFacts local) => new()
    {
        ["is_folder"] = JsonValue.Create(local.IsFolder),
        ["file_id"] = Json.Ticks(local.FileId),
        ["size"] = Json.Ticks(local.Size),
        ["mtime_ticks"] = Json.Ticks(local.MtimeTicks),
        ["cloud"] = Json.Ticks((long)local.Cloud),
    };

    public static JsonObject Remote(RemoteFacts remote) => new()
    {
        ["is_folder"] = JsonValue.Create(remote.IsFolder),
        ["id"] = Json.Text(remote.Id),
        ["rev"] = Json.Text(remote.Rev),
        ["hash"] = Json.Text(remote.Hash),
        ["size"] = Json.Ticks(remote.Size),
        ["modified"] = Json.Ticks(remote.Modified),
    };

    public static JsonObject Base(BaseFacts @base) => new()
    {
        ["is_folder"] = JsonValue.Create(@base.IsFolder),
        ["local_file_id"] = Json.Ticks(@base.LocalFileId),
        ["local_size"] = Json.Ticks(@base.LocalSize),
        ["local_mtime_ticks"] = Json.Ticks(@base.LocalMtimeTicks),
        ["remote_id"] = Json.Text(@base.RemoteId),
        ["remote_rev"] = Json.Text(@base.RemoteRev),
        ["remote_hash"] = Json.Text(@base.RemoteHash),
        ["remote_size"] = Json.Ticks(@base.RemoteSize),
        ["remote_modified"] = Json.Ticks(@base.RemoteModified),
        ["missed"] = JsonValue.Create(@base.Missed),
    };

    public static JsonObject Deletion(DeletionRecord deletion) => new()
    {
        ["is_deleted"] = JsonValue.Create(deletion.IsDeleted),
        ["deleted_at"] = Json.Time(deletion.DeletedAt),
        ["last_hash"] = Json.Text(deletion.LastHash),
    };

    public static JsonObject? Range(FirstSyncRange? range) => range is null ? null : new JsonObject
    {
        ["path"] = Json.Text(range.Path),
        ["differs"] = Json.Text(range.Differs.ToString()),
        ["one_side"] = Json.Text(range.OneSide.ToString()),
        ["since"] = Json.Time(range.Since),
        ["scanned"] = JsonValue.Create(range.Scanned),
    };

    public static JsonObject? Clock((TimeSpan Offset, TimeSpan Uncertainty)? clock) => clock is { } value
        ? new JsonObject { ["offset"] = Json.Span(value.Offset), ["uncertainty"] = Json.Span(value.Uncertainty) }
        : null;

    public static JsonObject Rules(PairRules rules) => new()
    {
        ["exclusions"] = Json.Array(rules.Exclusions.Select(e => new JsonObject
        {
            ["path"] = Json.Text(e.Path), ["kept"] = Json.Text(e.Kept.ToString()), ["since"] = Json.Time(e.Since),
        })),
        ["ignores"] = Json.Array(rules.Ignores.Select(r => new JsonObject { ["kind"] = Json.Text(r.Kind.ToString()), ["value"] = Json.Text(r.Value) })),
        ["new_files_online_only"] = JsonValue.Create(rules.NewFilesOnlineOnly),
        ["dropbox_icon"] = JsonValue.Create(rules.DropboxIcon),
        ["paused"] = JsonValue.Create(rules.Paused),
        ["resume_at"] = Json.Time(rules.ResumeAt),
        ["first_syncs"] = Json.Array(rules.FirstSyncs.Select(r => Range(r)!)),
        ["removals"] = Json.Array(rules.Removals.Select(r => new JsonObject
        {
            ["path"] = Json.Text(r.Path), ["side"] = Json.Text(r.Side.ToString()), ["root_id"] = Json.Text(r.RootId), ["version"] = Json.Text(r.Version),
        })),
        ["first_synced"] = JsonValue.Create(rules.FirstSynced),
        // null means inherit the app setting; false means explicitly off.
        ["fix_windows_names"] = rules.FixWindowsNames is { } fix ? JsonValue.Create(fix) : null,
    };

    /// <summary>A pair's definition with its rules.</summary>
    public static JsonObject Pair(PairDef pair) => new()
    {
        ["id"] = Json.Text(pair.Id), ["name"] = Json.Text(pair.Name), ["local_root"] = Json.Text(pair.LocalRoot),
        ["remote_root"] = Json.Text(pair.RemoteRoot), ["provider"] = Json.Text(pair.Provider), ["connection_id"] = Json.Text(pair.ConnectionId),
        ["rules"] = Rules(pair.Rules),
    };

    public static JsonObject? RulesOrNull(PairRules? rules) => rules is null ? null : Rules(rules);

    /// <summary>A keyed dictionary as a sorted array, or JSON null when the dictionary itself is null (a null base row set means settle the setup).</summary>
    public static JsonNode? Keyed<T>(IReadOnlyDictionary<string, T>? values, Func<T, JsonNode?> value)
    {
        if (values is null) return null;
        var array = new JsonArray();
        foreach (var pair in values.OrderBy(p => p.Key, StringComparer.Ordinal))
            array.Add(new JsonObject { ["key"] = Json.Text(pair.Key), ["value"] = value(pair.Value) });
        return array;
    }
}
