namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for AcceptRoots; Differs and OneSide choose the first sync when Choice is first-sync (app default when omitted).</summary>
public sealed record AcceptRoots([property: System.Text.Json.Serialization.JsonRequired] string Id, [property: System.Text.Json.Serialization.JsonRequired] string Choice,
    string? Differs = null, string? OneSide = null);
