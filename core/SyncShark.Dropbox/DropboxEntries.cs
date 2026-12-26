using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>Decodes metadata once, retaining unreadable entries as present rather than
/// deleted.</summary>
internal static class DropboxEntries
{
    internal static string Required(JsonElement value, string key) =>
        StringValue(DropboxErrors.Field(value, key)) is { Length: > 0 } text ? text
        : throw new InvalidDataException();
    // The caller places the path: a listing under its root, a lookup or a write against the path it
    // asked for.
    internal static RemoteSeen Parse(JsonElement value, string? kind = null)
    {
        string path = Required(value, PathDisplay);
        path = path[..1] + RelativePaths.StoredPath(path[1..]);
        string? tag = DropboxErrors.Union(value) ?? kind;
        if (tag == TagDeleted)
            return new(path, null);
        var id = StringValue(DropboxErrors.Field(value, Id)) ?? "";
        if (tag == TagFolder)
            return new(path, new(true, id, null, null, id.Length > 0 ? 0 : -1, 0));
        if (tag is not (TagFile or TagSuccess))
            throw new InvalidDataException();
        var rev = StringValue(DropboxErrors.Field(value, Rev));
        var hash = StringValue(DropboxErrors.Field(value, DropboxProtocol.ContentHash));
        var time = DropboxErrors.Field(value, ClientModified);
        var size = DropboxErrors.Field(value, Size);
        bool dated = time.ValueKind == JsonValueKind.String && time.TryGetDateTimeOffset(out _);
        var downloadable = DropboxErrors.Field(value, IsDownloadable).ValueKind;
        bool readable = id.Length != 0 && !string.IsNullOrEmpty(
            rev) && dated && size.ValueKind == JsonValueKind.Number;
        long bytes = downloadable == JsonValueKind.False ? RemoteFacts.NonDownloadable :
            readable && downloadable is JsonValueKind.True or JsonValueKind.Undefined
                && size.TryGetInt64(out long n) && n >= 0 ? n : -1;
        return new(path, new(false, id, rev, hash, bytes, dated
            ? time.GetDateTimeOffset().ToUnixTimeSeconds() : 0));
    }
    internal static WriteResult Written(JsonElement metadata, string path, string? kind = null,
        long? bytes = null, string? hash = null)
    {
        var entry = Parse(metadata, kind);
        if (!PathNames.Same(entry.Path, path) || entry.Facts is not { Size: >= 0 } facts
            || (kind == TagFolder && !facts.IsFolder) ||
            (bytes.HasValue && (facts.IsFolder || facts.Size != bytes
                || !string.Equals(facts.Hash, hash, StringComparison.OrdinalIgnoreCase))))
            return DropboxErrors.Unknown;
        return new(Outcome.Done, facts, null, null);
    }
}
