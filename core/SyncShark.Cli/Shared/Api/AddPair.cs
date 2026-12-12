namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for pair.add; FirstSync (who wins) and OneSide choose this pair's first sync only (app default when omitted).
/// Ignores are stored with the new pair, so its first run already honours them.</summary>
public sealed record AddPair([property: System.Text.Json.Serialization.JsonRequired] string Name, [property: System.Text.Json.Serialization.JsonRequired] string Local, [property: System.Text.Json.Serialization.JsonRequired] string Remote, [property: System.Text.Json.Serialization.JsonRequired] string Account, string? FirstSync = null, string? OneSide = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IgnoreRule[]? Ignores = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] FolderStateChange[]? Rows = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Preview = false);
