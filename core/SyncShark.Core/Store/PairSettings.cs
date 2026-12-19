using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

/// <summary>One pair's definition in the settings file: what the user chose for the pair, without its sync state. Exclusions carry
/// path and kept side only; Paused is the pause with no resume time.</summary>
internal sealed record PairSettings(string Name, string LocalRoot, string RemoteRoot, string Provider, string ConnectionId,
    IReadOnlyList<Exclusion> Exclusions, IReadOnlyList<IgnoreRule> Ignores,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool NewFilesOnlineOnly = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DropboxIcon = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Paused = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? FixWindowsNames = null)
{
    // A pair is its row, which holds its sync state, joined with its definition in the settings; a row with no definition is no pair.
    internal static PairDef? Read(SettingsFile settings, SqliteDataReader r)
    {
        var id = (string)r["id"];
        if (!settings.Pairs.TryGetValue(id, out var d)) return null;
        var state = JsonSerializer.Deserialize<PairRules>((string)r["state_json"], PairStore.Json) ?? throw new InvalidDataException(id);
        var since = state.Exclusions.ToLookup(e => PathNames.Key(e.Path), e => e.Since);
        var rules = state with { Exclusions = [.. d.Exclusions.Select(e => e with { Since = since[PathNames.Key(e.Path)].FirstOrDefault() })], Ignores = d.Ignores,
            NewFilesOnlineOnly = d.NewFilesOnlineOnly, DropboxIcon = d.DropboxIcon, Paused = d.Paused || state.ResumeAt != null, FixWindowsNames = d.FixWindowsNames };
        return new(id, d.Name, d.LocalRoot, d.RemoteRoot, d.Provider, d.ConnectionId, rules, StoreConnection.Num(r, "local_volume_serial")is long serial ? new(serial, (string)r["local_root_file_id"], (string)r["remote_root_id"], (string)r["remote_namespace_id"]) : null, StoreConnection.Str(r, "last_error"))
            { LocalDriveType = (DriveType?)StoreConnection.Num(r, "local_drive_type") };
    }
    /// <summary>The pair's definition as the settings file holds it.</summary>
    internal static PairSettings Definition(PairDef pair) => new(pair.Name, pair.LocalRoot, pair.RemoteRoot, pair.Provider, pair.ConnectionId,
        [.. pair.Rules.Exclusions.Select(e => e with { Since = null })], pair.Rules.Ignores, pair.Rules.NewFilesOnlineOnly, pair.Rules.DropboxIcon,
        pair.Rules.Paused && pair.Rules.ResumeAt == null, pair.Rules.FixWindowsNames);
    // By value, lists included, so a write that leaves the definition as it was saves no file.
    public bool Equals(PairSettings? other) => other is not null && (Name, LocalRoot, RemoteRoot, Provider, ConnectionId, NewFilesOnlineOnly, DropboxIcon, Paused, FixWindowsNames)
        == (other.Name, other.LocalRoot, other.RemoteRoot, other.Provider, other.ConnectionId, other.NewFilesOnlineOnly, other.DropboxIcon, other.Paused, other.FixWindowsNames)
        && Exclusions.SequenceEqual(other.Exclusions) && Ignores.SequenceEqual(other.Ignores);
    public override int GetHashCode() => HashCode.Combine(Name, LocalRoot, RemoteRoot, ConnectionId);
}
