namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for AcceptRoots; Differs and OneSide choose the first sync when Choice is first-sync (app default when omitted).
/// Account with Remote, its Dropbox folder, moves a pair whose first sync never completed and starts it afresh; Ignores, when given, are its rules from that first run.</summary>
public sealed record AcceptRoots([property: System.Text.Json.Serialization.JsonRequired] string Id, [property: System.Text.Json.Serialization.JsonRequired] string Choice,
    string? Differs = null, string? OneSide = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Account = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Remote = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IgnoreRule[]? Ignores = null);
