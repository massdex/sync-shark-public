using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

/// <summary>Requests uploads from local sources into an account.</summary>
public sealed record ItemUpload([property: JsonRequired] string Account, [property: JsonRequired] UploadEntry[] Items) : IFileSelection<UploadEntry>
{
    IFileSelection IFileSelection<UploadEntry>.WithItems(UploadEntry[] items) => this with { Items=items };
    string IFileSelection.PathAt(int index) => Items[index].Source;
}
