using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Keeps an item on this PC, or makes it online-only.</summary>
public sealed record Pin([property: JsonRequired] string Pair, [property: JsonRequired] string Path, [property: JsonRequired] bool Pinned);
