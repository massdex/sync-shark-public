using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Polls the selected account for changes after a folder listing.</summary>
/// <param name="Account">The account that supplied the listing.</param>
/// <param name="Cursor">The provider cursor returned by that listing or its last poll.</param>
public sealed record FolderChanges([property: JsonRequired] string Account, [property: JsonRequired] string Cursor) : ICursorListingRequest;
