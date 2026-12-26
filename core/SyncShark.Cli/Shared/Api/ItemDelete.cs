using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

/// <summary>Requests deletion of the selected live items in one account; with <paramref name="OnlyEmpty"/> the one selected folder goes only while nothing is in it.</summary>
public sealed record ItemDelete([property: JsonRequired] string Account, [property: JsonRequired] LiveItem[] Items,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool OnlyEmpty = false) : IFileSelection<LiveItem>
{
    IFileSelection IFileSelection<LiveItem>.WithItems(LiveItem[] items) => this with { Items=items };
    string IFileSelection.PathAt(int index) => Items[index].Path;
}
