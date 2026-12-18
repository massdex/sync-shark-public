namespace SyncShark.Cli.Shared.Api;

public sealed record RemovePair([property: System.Text.Json.Serialization.JsonRequired] string Id, string? Choice = null);
