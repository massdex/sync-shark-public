using System.Text.Json.Serialization;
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
    // By value, lists included, so a write that leaves the definition as it was saves no file.
    public bool Equals(PairSettings? other) => other is not null && (Name, LocalRoot, RemoteRoot, Provider, ConnectionId, NewFilesOnlineOnly, DropboxIcon, Paused, FixWindowsNames)
        == (other.Name, other.LocalRoot, other.RemoteRoot, other.Provider, other.ConnectionId, other.NewFilesOnlineOnly, other.DropboxIcon, other.Paused, other.FixWindowsNames)
        && Exclusions.SequenceEqual(other.Exclusions) && Ignores.SequenceEqual(other.Ignores);
    public override int GetHashCode() => HashCode.Combine(Name, LocalRoot, RemoteRoot, ConnectionId);
}
