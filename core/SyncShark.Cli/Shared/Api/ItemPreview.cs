using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

/// <summary>Requests a preview of one account file.</summary>
public sealed record ItemPreview([property: JsonRequired] string Account, [property: JsonRequired] string Path);
