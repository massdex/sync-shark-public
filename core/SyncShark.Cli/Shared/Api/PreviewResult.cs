namespace SyncShark.Cli.Shared.Api;
/// <summary>Describes the preview format and optional streaming URL.</summary>
public sealed record PreviewResult(string Kind,string? Url=null) {
    /// <summary>The kinds a client treats in their own way; file-thumbnails.json names them alike.</summary>
    public const string Pdf = "pdf", Video = "video";
}
