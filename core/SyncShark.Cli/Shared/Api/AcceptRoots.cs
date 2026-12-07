namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for AcceptRoots.</summary>
public sealed record AcceptRoots([property: System.Text.Json.Serialization.JsonRequired] string Id, [property: System.Text.Json.Serialization.JsonRequired] string Choice);
