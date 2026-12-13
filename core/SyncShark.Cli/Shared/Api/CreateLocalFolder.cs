using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

/// <summary>Create a non-replacing child in a selected PC folder.</summary>
public sealed record CreateLocalFolder([property: JsonRequired, JsonPropertyName(CreateLocalFolder.ParentField)] string LocalParent, [property: JsonRequired] string Name)
{
    internal const string ParentField = "localParent";
}
