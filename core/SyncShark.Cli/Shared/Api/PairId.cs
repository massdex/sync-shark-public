using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Names one pair; DefinitionOnly leaves out history and notice counts.</summary>
public sealed record PairId([property: JsonRequired] string Id, bool DefinitionOnly = false);
