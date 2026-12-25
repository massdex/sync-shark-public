using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Removes one pair; Choice says what happens to its online-only files.</summary>
public sealed record RemovePair([property: JsonRequired] string Id, string? Choice = null);
