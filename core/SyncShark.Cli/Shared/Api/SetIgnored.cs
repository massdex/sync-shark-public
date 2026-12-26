using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for SetIgnored; Mute targets the item independently of its current issue. Otherwise, with Notice, the stored path acts only while its row still holds that reason with the opposite visibility.</summary>
public sealed record SetIgnored([property: JsonRequired] string Pair, [property: JsonRequired] string Path, [property: JsonRequired] bool Ignored, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Notice = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Mute = false);
