using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Deletes for good the version the recovery bin refused, only while the notice still names it.</summary>
public sealed record DeleteRefusedVersion([property: JsonRequired] string Pair, [property: JsonRequired] string Path, [property: JsonRequired] string Version);
