using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

/// <summary>Requests restoration of the selected file versions.</summary>
public sealed record ItemRestore([property: JsonRequired] string Account, [property: JsonRequired] VersionItem[] Items) : IFileSelection<VersionItem>
{
    IFileSelection IFileSelection<VersionItem>.WithItems(VersionItem[] items) => this with { Items=items };
    string IFileSelection.PathAt(int index) => Items[index].Path;
}
