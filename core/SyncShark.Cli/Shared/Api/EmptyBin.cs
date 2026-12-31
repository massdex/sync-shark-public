using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Previews emptying the private bin without deleting anything; an explicit false confirms permanent removal.
/// A preview answers with the size the host knows; Recount asks it to count the bin again first.</summary>
public sealed record EmptyBin([property: JsonRequired] bool Preview, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Recount = false);
