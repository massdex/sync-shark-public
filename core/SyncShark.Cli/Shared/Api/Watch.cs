namespace SyncShark.Cli.Shared.Api;

public sealed record Watch([property: System.Text.Json.Serialization.JsonRequired] long Generation, string? Pair = null, string? Log = null, long? Position = null);
