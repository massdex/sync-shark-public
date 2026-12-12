namespace SyncShark.Cli.Shared.Api;
/// <summary>Describes the preview format and optional streaming URL.</summary>
public sealed record PreviewResult(string Kind,string? Url=null);
