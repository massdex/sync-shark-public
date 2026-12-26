using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>The small picture of one file as Base64 JPEG, or none when Dropbox has none.</summary>
public sealed record Thumbnail(string Path, string? Jpeg);
