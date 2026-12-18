namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for SetIgnored; Mute targets the item independently of its current issue. Otherwise, with Notice, the stored path acts only while its row still holds that reason with the opposite visibility.</summary>
public sealed record SetIgnored([property: System.Text.Json.Serialization.JsonRequired] string Pair, [property: System.Text.Json.Serialization.JsonRequired] string Path, [property: System.Text.Json.Serialization.JsonRequired] bool Ignored, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Notice = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Mute = false);
