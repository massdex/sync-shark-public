using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

public sealed record ItemUpload([property: JsonRequired] string Account, [property: JsonRequired] UploadEntry[] Items) : IFileSelection
{
    int IFileSelection.Count => Items.Length;
    IFileSelection IFileSelection.Slice(int start,int count) => this with { Items=Items[start..(start+count)] };
    string IFileSelection.PathAt(int index) => Items[index].Source;
}
