using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace SyncShark.Google;

/// <summary>Reads Google account and folder metadata with a bearer scoped to one request.</summary>
/// <param name="http">An offline wire or a dedicated client without redirects, cookies or default credentials.
/// Omit to use the shared, cookieless Google client.</param>
public sealed class DriveApi(HttpClient? http = null)
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    });
    private static readonly JsonDocument Catalog = EmbeddedJson.Load(typeof(DriveApi).Assembly,
        "SyncShark.GoogleRoutes.json");
    internal static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };
    internal static string Route(string key) => Catalog.RootElement.GetProperty(key).GetString()!;

    internal static string? Value(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var field) &&
        field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    internal static string Required(JsonElement obj, string key) =>
        Value(obj, key) is { } value && !string.IsNullOrWhiteSpace(value) ? value :
            throw new InvalidDataException(Text.Get(TextKey.GoogleAccessRefused));

    // Never propagate the wire body, request URI or transport exception to diagnostics.
    internal async Task<JsonDocument> SendAsync(string url, string? access, CancellationToken ct,
        Dictionary<string, string>? form = null)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var request = new HttpRequestMessage(form == null ? HttpMethod.Get : HttpMethod.Post, url);
            if (form != null) request.Content = new FormUrlEncodedContent(form);
            if (access != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            using var response = await (http ?? Client).SendAsync(request, ct);
            var status = response.StatusCode;
            if (status == HttpStatusCode.OK)
                return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), Strict, ct);
            if (status == HttpStatusCode.BadRequest && form?.ContainsKey("refresh_token") == true)
            {
                using var error = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), Strict, ct);
                if (Value(error.RootElement, "error") == "invalid_grant")
                    throw new RemoteReadStoppedException(TextKey.GoogleReconnect, Text.Get(TextKey.GoogleReconnect));
            }
            throw new HttpRequestException(Text.Get(TextKey.GoogleUnavailable), null, status);
        }
        catch (RemoteReadStoppedException) { throw; }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            ct.ThrowIfCancellationRequested();
            throw new HttpRequestException(Text.Get(TextKey.GoogleUnavailable), null,
                (e as HttpRequestException)?.StatusCode);
        }
    }

    /// <summary>Reads the display name and optional quota in bytes without retaining either.</summary>
    public async Task<(string Label, ulong? Used, ulong? Limit)> AccountAsync(string access, CancellationToken ct)
    {
        using var reply = await SendAsync(Route("about"), access, ct);
        var root = reply.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("user", out var user))
            throw new InvalidDataException(Text.Get(TextKey.GoogleAccessRefused));
        root.TryGetProperty("storageQuota", out var quota);
        ulong? Bytes(string key) => ulong.TryParse(Value(quota, key), NumberStyles.None,
            CultureInfo.InvariantCulture, out var bytes) ? bytes : null;
        return (Required(user, "displayName"), Bytes("usage"), Bytes("limit"));
    }

    private static bool Folder(JsonElement item) => Value(item, "mimeType") == Route("folderType") &&
        item.TryGetProperty("trashed", out var trashed) && trashed.ValueKind == JsonValueKind.False &&
        !item.TryGetProperty("driveId", out _);

    internal async Task<string> ResolveAsync(string access, string parentId, CancellationToken ct)
    {
        if (parentId is "." or ".." || parentId.Length != 0 && string.IsNullOrWhiteSpace(parentId))
            throw new ArgumentException(nameof(parentId));
        var id = parentId.Length == 0 ? "root" : Uri.EscapeDataString(parentId);
        using var reply = await FolderRequestAsync($"{Route("files")}/{id}?fields={Route("folderFields")}", access, ct);
        var folder = reply.RootElement;
        var actual = Value(folder, "id");
        if (!Folder(folder) || string.IsNullOrWhiteSpace(actual) || actual == "root" ||
            parentId.Length != 0 && actual != parentId || !folder.TryGetProperty("capabilities", out var caps) ||
            caps.ValueKind != JsonValueKind.Object || !caps.TryGetProperty("canListChildren", out var canList) ||
            canList.ValueKind != JsonValueKind.True)
            throw new InvalidDataException(Text.Get(TextKey.FolderUnavailable));
        return actual;
    }

    private async Task<JsonDocument> FolderRequestAsync(string url, string access, CancellationToken ct)
    {
        try { return await SendAsync(url, access, ct); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidDataException(Text.Get(TextKey.FolderUnavailable));
        }
    }

    /// <summary>Emits each child by ID, returning the resolved parent only after the last complete page.</summary>
    public async Task<string> FoldersAsync(string access, string parentId, Func<string, string, Task> emit,
        CancellationToken ct)
    {
        var parent = await ResolveAsync(access, parentId, ct);
        var literal = parent.Replace("\\", "\\\\").Replace("'", "\\'");
        var query = $"'{literal}' in parents and mimeType = '{Route("folderType")}' and trashed = false";
        var url = $"{Route("files")}?fields={Route("listFields")}&q={Uri.EscapeDataString(query)}";
        string? token = null;
        do
        {
            var page = token == null ? url : url + "&pageToken=" + Uri.EscapeDataString(token);
            using var reply = await FolderRequestAsync(page, access, ct);
            var root = reply.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("incompleteSearch", out var incomplete) ||
                incomplete.ValueKind != JsonValueKind.False || !root.TryGetProperty("files", out var children) ||
                children.ValueKind != JsonValueKind.Array) throw Incomplete();
            foreach (var child in children.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                var id = Value(child, "id");
                var name = Value(child, "name");
                if (!Folder(child) || string.IsNullOrWhiteSpace(id) || id == parent || string.IsNullOrEmpty(name) ||
                    !child.TryGetProperty("parents", out var parents) || parents.ValueKind != JsonValueKind.Array ||
                    parents.GetArrayLength() != 1 || parents[0].ValueKind != JsonValueKind.String ||
                    !parents[0].ValueEquals(parent)) throw Incomplete();
                await emit(id, name);
            }
            if (!root.TryGetProperty("nextPageToken", out _)) break;
            var next = Value(root, "nextPageToken");
            if (string.IsNullOrWhiteSpace(next) || next == token) throw Incomplete();
            token = next;
        } while (true);
        ct.ThrowIfCancellationRequested();
        return parent;
    }

    private static InventoryIncompleteException Incomplete() => new(Text.Get(TextKey.FolderListIncomplete), null);
}
