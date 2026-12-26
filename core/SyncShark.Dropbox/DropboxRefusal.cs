using System.Net;
using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>What Dropbox answered to one refused request; the error is null when it named
/// none.</summary>
internal sealed record DropboxRefusal(string Route, HttpStatusCode Status, string? Reason,
    JsonElement? Error);
