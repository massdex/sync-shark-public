using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

/// <summary>Requests the selected versions be downloaded into a local directory.</summary>
public sealed record ItemDownload([property: JsonRequired] string Account, [property: JsonRequired] VersionItem[] Items, [property: JsonRequired] string Target) : IFileSelection<VersionItem>
{
    IFileSelection IFileSelection<VersionItem>.WithItems(VersionItem[] items) => this with { Items=items };
    string IFileSelection.PathAt(int index) => Items[index].Path;
}
