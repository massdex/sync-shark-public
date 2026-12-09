namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for PairId.</summary>
public sealed record PairId([property: System.Text.Json.Serialization.JsonRequired] string Id, bool DefinitionOnly = false);
