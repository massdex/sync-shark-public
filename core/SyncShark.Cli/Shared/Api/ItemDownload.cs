using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

public sealed record ItemDownload([property: JsonRequired] string Account, [property: JsonRequired] VersionItem[] Items, [property: JsonRequired] string Target) : IFileSelection
{
    int IFileSelection.Count => Items.Length;
    IFileSelection IFileSelection.Slice(int start,int count) => this with { Items=Items[start..(start+count)] };
    string IFileSelection.PathAt(int index) => Items[index].Path;
}
