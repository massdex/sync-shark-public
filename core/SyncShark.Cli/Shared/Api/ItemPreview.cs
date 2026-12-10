using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

public sealed record ItemPreview([property: JsonRequired] string Account, [property: JsonRequired] string Path);
