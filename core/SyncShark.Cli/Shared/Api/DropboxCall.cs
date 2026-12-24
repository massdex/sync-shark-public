using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One catalog request; omission of the preview flag never confirms a write.</summary>
public sealed record DropboxCall([property: JsonRequired] string Account, [property: JsonRequired] string Route,
    [property: JsonRequired] bool Preview, string? Body = null, string? In = null, string? Out = null);
