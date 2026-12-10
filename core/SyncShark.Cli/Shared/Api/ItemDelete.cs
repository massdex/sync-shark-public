using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

public sealed record ItemDelete([property: JsonRequired] string Account, [property: JsonRequired] LiveItem[] Items) : IFileSelection
{
    int IFileSelection.Count => Items.Length;
    IFileSelection IFileSelection.Slice(int start,int count) => this with { Items=Items[start..(start+count)] };
    string IFileSelection.PathAt(int index) => Items[index].Path;
}
