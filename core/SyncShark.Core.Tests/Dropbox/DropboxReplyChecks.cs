using System.Text.Json;
using SyncShark.Dropbox;
namespace SyncShark.Core.Tests.Dropbox;
internal static class DropboxReplyChecks
{
    public static async Task Run()
    {
        using var empty = new ByteArrayContent([]); using var value = new StringContent("null"); using var invalid = new StringContent("{}{}");
        Check.Require((await DropboxReply.ReadAsync(empty, default)).ValueKind == JsonValueKind.Undefined, "empty is void");
        Check.Require((await DropboxReply.ReadAsync(value, default)).ValueKind == JsonValueKind.Null, "JSON null is a value");
        try { await DropboxReply.ReadAsync(invalid, default); throw new InvalidDataException("trailing JSON accepted"); } catch (JsonException) { }
    }
}
