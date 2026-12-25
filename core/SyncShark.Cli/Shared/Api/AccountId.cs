using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Names one connected account.</summary>
public sealed record AccountId([property: JsonRequired] string Id);
