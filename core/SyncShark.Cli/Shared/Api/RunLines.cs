namespace SyncShark.Cli.Shared.Api;

public sealed record RunLines([property: System.Text.Json.Serialization.JsonRequired] string Pair, [property: System.Text.Json.Serialization.JsonRequired] string Log, long After = 0, bool ShowFiles = false, long? End = null);
