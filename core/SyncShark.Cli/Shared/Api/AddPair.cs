namespace SyncShark.Cli.Shared.Api;

public sealed record AddPair([property: System.Text.Json.Serialization.JsonRequired] string Name, [property: System.Text.Json.Serialization.JsonRequired] string Local, [property: System.Text.Json.Serialization.JsonRequired] string Remote, [property: System.Text.Json.Serialization.JsonRequired] string Account, string? FirstSync = null);
