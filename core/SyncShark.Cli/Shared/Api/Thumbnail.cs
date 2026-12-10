using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

public sealed record Thumbnail(string Path, string? Jpeg);
