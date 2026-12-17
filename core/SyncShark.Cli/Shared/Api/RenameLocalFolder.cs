using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

/// <summary>Rename the selected PC child only while its identity matches.</summary>
public sealed record RenameLocalFolder([property: JsonRequired, JsonPropertyName(CreateLocalFolder.ParentField)] string LocalParent, [property: JsonRequired] string OldName, [property: JsonRequired] string Name, [property: JsonRequired] CreatedLocalFolder Expected);
