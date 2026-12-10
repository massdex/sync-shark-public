using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

public sealed record ItemRevisions([property: JsonRequired] string Account, [property: JsonRequired] string Path);
