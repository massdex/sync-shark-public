using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

/// <summary>Requests the available revisions of one account file.</summary>
public sealed record ItemRevisions([property: JsonRequired] string Account, [property: JsonRequired] string Path);
