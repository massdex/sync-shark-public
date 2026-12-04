namespace SyncShark.Cli.Shared.Api;

public sealed record RunList([property: System.Text.Json.Serialization.JsonRequired] string Pair, string? After = null);
