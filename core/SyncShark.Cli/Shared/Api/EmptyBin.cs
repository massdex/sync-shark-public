using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Previews emptying the private bin without deleting anything; an explicit false confirms permanent removal.</summary>
public sealed record EmptyBin([property: JsonRequired] bool Preview);
