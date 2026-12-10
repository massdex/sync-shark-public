using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

public sealed record ItemLink([property: JsonRequired] string Account, [property: JsonRequired] string[] Paths) : IFileSelection
{
    int IFileSelection.Count => Paths.Length;
    IFileSelection IFileSelection.Slice(int start,int count) => this with { Paths=Paths[start..(start+count)] };
    string IFileSelection.PathAt(int index) => Paths[index];
}
