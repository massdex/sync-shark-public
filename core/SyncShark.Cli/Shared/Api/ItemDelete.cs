using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

/// <summary>Requests deletion of the selected live items in one account.</summary>
public sealed record ItemDelete([property: JsonRequired] string Account, [property: JsonRequired] LiveItem[] Items) : IFileSelection<LiveItem>
{
    IFileSelection IFileSelection<LiveItem>.WithItems(LiveItem[] items) => this with { Items=items };
    string IFileSelection.PathAt(int index) => Items[index].Path;
}
