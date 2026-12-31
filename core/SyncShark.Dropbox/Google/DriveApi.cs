using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using SyncShark.Dropbox;

namespace SyncShark.Google;

/// <summary>Reads Google account and folder metadata with a bearer scoped to one request.</summary>
/// <param name="http">An offline wire or a dedicated client without redirects, cookies or default credentials.
/// Omit to use the shared, cookieless Google client.</param>
public sealed class DriveApi(HttpClient? http = null)
{
    private static readonly Lazy<HttpClient> Client = new(() => CreateClient(SettingsParser.Load()));
    internal static HttpClient CreateClient(EngineSettings settings) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PlaintextStreamFilter = (context, _) => ValueTask.FromResult<Stream>(new ProviderActivityStream(context.PlaintextStream,
            ResponseStream.OrdinaryAllowance, ResponseStream.OrdinaryAllowance, settings.Clock, settings.StreamCopyBufferBytes))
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

    /// <summary>Hashes ordinary Drive content, including offline copies.</summary>
    public static IContentHash NewHash() => new DriveHash();

    /// <summary>Bind a verified account once; its pairs and their observers share transfer admission.</summary>
    public Func<PairDef, (IRemoteReader Reader, IRemoteWriter Writer)> Bind(string account,
        Func<CancellationToken, Task<string>> open, EngineSettings settings, TextKey pending,
        Func<string, string[], string[], CancellationToken, Task<IReadOnlyList<ItemRow>>> readRows)
    {
        if (!Connections.IsGoogle(account)) throw new InvalidDataException(Text.Get(TextKey.GoogleAccountMismatch));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(settings.StoreBatchRows);
        var api = http == null ? new DriveApi(CreateClient(settings)) : this;
        var transfers = DriveMedia.Transfers(api, settings, open);
        return pair =>
        {
            if (pair.Provider != Connections.GoogleService || pair.ConnectionId != account || string.IsNullOrWhiteSpace(pair.RemoteRootId) ||
                PathNames.TrimDropboxRoot(pair.RemoteRoot).Length != 0 || pair.RemoteRootId == "root")
                throw new InvalidDataException(Text.Get(TextKey.FolderUnavailable));
            var provider = new DriveProvider(api, pair, open, settings.StoreBatchRows, pending, readRows,
                transfers.Download, transfers.Admit, transfers.Finished);
            return (provider, provider);
        };
    }

    // Never propagate the wire body, request URI or transport exception to diagnostics.
    private static HttpRequestException Unavailable(Exception error, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return new HttpRequestException(Text.Get(TextKey.GoogleUnavailable), null, (error as HttpRequestException)?.StatusCode);
    }

    internal async Task<JsonDocument> SendAsync(string url, string? access, CancellationToken ct,
        Dictionary<string, string>? form = null, (Action SlowDown, int Limit)? transfer = null)
    {
        using var response = await RequestAsync(url, access, ct, form, transfer);
        try
        {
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
        catch (JsonException) when (response.StatusCode == HttpStatusCode.OK && !ct.IsCancellationRequested)
        {
            throw new HttpRequestException(Text.Get(TextKey.GoogleUnavailable), null, response.StatusCode);
        }
        catch (RemoteReadStoppedException) { throw; }
        catch (Exception e) when (e is not OutOfMemoryException) { throw Unavailable(e, ct); }
    }

    internal async Task<HttpResponseMessage> RequestAsync(string url, string? access, CancellationToken ct,
        Dictionary<string, string>? form = null,
        (Action SlowDown, int Limit)? transfer = null)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var request = new HttpRequestMessage(form == null ? HttpMethod.Get : HttpMethod.Post, url);
            if (form != null) request.Content = new FormUrlEncodedContent(form);
            if (access != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            var completion = transfer == null ? HttpCompletionOption.ResponseContentRead : HttpCompletionOption.ResponseHeadersRead;
            var response = await (http ?? Client.Value).SendAsync(request, completion, ct);
            if (response.StatusCode == HttpStatusCode.OK || transfer == null && (form != null || response.StatusCode != HttpStatusCode.Forbidden))
                return response;
            using (response)
            {
                // A quota refusal says nothing about the item.
                var limited = response.StatusCode == HttpStatusCode.TooManyRequests ||
                    response.StatusCode == HttpStatusCode.Forbidden && await RateLimitedAsync(response.Content, transfer?.Limit, ct);
                if (limited) transfer?.SlowDown();
                throw new HttpRequestException(Text.Get(TextKey.GoogleUnavailable), null,
                    limited ? HttpStatusCode.TooManyRequests : response.StatusCode);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { throw Unavailable(e, ct); }
    }

    private static async Task<bool> RateLimitedAsync(HttpContent content, int? limit, CancellationToken ct)
    {
        const string project = "rateLimitExceeded", user = "userRateLimitExceeded", daily = "dailyLimitExceeded";
        try
        {
            if (limit is { } bytes) await content.LoadIntoBufferAsync(bytes, ct);
            using var body = await JsonDocument.ParseAsync(await content.ReadAsStreamAsync(ct), Strict, ct);
            return body.RootElement.ValueKind == JsonValueKind.Object && body.RootElement.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.Object && error.TryGetProperty("errors", out var reasons) &&
                reasons.ValueKind == JsonValueKind.Array && reasons.EnumerateArray().Any(e => Value(e, "reason") is project or user or daily);
        }
        catch (Exception e) when (e is JsonException or IOException or HttpRequestException)
        {
            // An unreadable refusal still carries its HTTP status, but proves no rate limit.
            ct.ThrowIfCancellationRequested();
            return false;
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

    internal static bool Available(JsonElement item) => item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty("trashed", out var trashed) && trashed.ValueKind == JsonValueKind.False &&
        !item.TryGetProperty("driveId", out _);

    internal static string? Parent(JsonElement item) => item.TryGetProperty("parents", out var parents) &&
        parents.ValueKind == JsonValueKind.Array && parents.GetArrayLength() == 1 &&
        parents[0].ValueKind == JsonValueKind.String ? parents[0].GetString() : null;

    private static JsonValueKind CanList(JsonElement item) => item.TryGetProperty("capabilities", out var caps) &&
        caps.ValueKind == JsonValueKind.Object && caps.TryGetProperty("canListChildren", out var canList) ? canList.ValueKind : default;

    internal static string FileUrl(string id) => id is "." or ".." || string.IsNullOrWhiteSpace(id)
        ? throw new ArgumentException(nameof(id)) : $"{Route("files")}/{Uri.EscapeDataString(id)}";

    /// <summary>Proves the exact selection is under this account's My Drive. Empty selects My Drive itself.</summary>
    /// <param name="access">The access value of the account.</param>
    /// <param name="parentId">The folder's ID.</param>
    /// <param name="ct">Ends the wait.</param>
    /// <param name="known">The folder was proved before: only what Google says against it is then told as its loss, and an incomplete answer as a failure of the service.</param>
    public async Task<string> ResolveAsync(string access, string parentId, CancellationToken ct, bool known = false)
    {
        var (root, _, _) = await FolderAsync(access, "", ct, known: known);
        if (parentId.Length == 0) return root;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var id = parentId; id != root;)
        {
            if (!seen.Add(id)) throw Unproved(known);
            var (_, parent, _) = await FolderAsync(access, id, ct, checkName: true, known);
            if (string.IsNullOrWhiteSpace(parent)) throw Unproved(known);
            id = parent;
        }
        return parentId;
    }

    private static Exception Unproved(bool known) => known
        ? new HttpRequestException(Text.Get(TextKey.GoogleUnavailable), null, HttpStatusCode.OK)
        : new InvalidDataException(Text.Get(TextKey.FolderUnavailable));

    private async Task<(string Id, string? Parent, string? Name)> FolderAsync(string access, string parentId, CancellationToken ct, bool checkName = false, bool known = false)
    {
        using var reply = await FolderRequestAsync($"{FileUrl(parentId.Length == 0 ? "root" : parentId)}?fields={Route("folderFields")}", access, ct);
        var folder = reply.RootElement;
        string? Said(string key) => Value(folder, key) is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;
        var (actual, type, name) = (Said("id"), Said("mimeType"), Value(folder, "name"));
        var trashed = folder.ValueKind == JsonValueKind.Object && folder.TryGetProperty("trashed", out var flag) ? flag.ValueKind : default;
        var drive = folder.ValueKind == JsonValueKind.Object && folder.TryGetProperty("driveId", out var shared) ? shared : default;
        var canList = folder.ValueKind == JsonValueKind.Object ? CanList(folder) : default;
        // Google says that the folder is in the bin, in a shared drive, another one, closed to this account or inside a reserved one.
        if (trashed == JsonValueKind.True || drive.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(drive.GetString()) || actual != null && parentId.Length != 0 && actual != parentId || canList == JsonValueKind.False || checkName && name != null && IgnoreRule.IsIgnored(name, true, [IgnoreRule.Reserved]))
            throw new InvalidDataException(Text.Get(TextKey.FolderUnavailable));
        if (trashed != JsonValueKind.False || drive.ValueKind != JsonValueKind.Undefined || type != Route("folderType") || actual is null or "root" || canList != JsonValueKind.True || checkName && string.IsNullOrEmpty(name))
            throw Unproved(known);
        return (actual, Parent(folder), name);
    }

    private async Task<JsonDocument> FolderRequestAsync(string url, string access, CancellationToken ct)
    {
        try { return await SendAsync(url, access, ct); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidDataException(Text.Get(TextKey.FolderUnavailable));
        }
    }

    /// <summary>Emits each child by ID, returning the resolved parent and the name Google gives it only after the last complete page.</summary>
    public async Task<(string Id, string? Name)> FoldersAsync(string access, string parentId, Func<string, string, Task> emit,
        CancellationToken ct)
    {
        var (parent, _, name) = await FolderAsync(access, parentId, ct);
        await ListParentAsync(access, parent, true, (id, child, _, _) => emit(id, child), null, ct);
        return (parent, name);
    }

    /// <summary>Streams one parent's inventory. Discard removes provisional rows before a rejected continuation restarts.</summary>
    public Task ListParentAsync(string access, string parent,
        Func<(string Id, string Name, string Type, string? Version, string? Head, string? Size, string? Modified, string? Hash, bool Closed), Task> emit,
        Action discard, CancellationToken ct) => ListParentAsync(access, parent, false, (id, name, type, child) => emit((
            id, name, type, Value(child, "version"),
            Value(child, "headRevisionId"), Value(child, "size"), Value(child, "modifiedTime"), Value(child, "md5Checksum"), CanList(child) == JsonValueKind.False)), discard, ct);

    // One Drive parent listing owns page tokens, validates each returned child and restarts from the same query on a discarded token, so splitting that session would divide progress and completeness.
    private async Task ListParentAsync(string access, string parent, bool foldersOnly, Func<string, string, string, JsonElement, Task> emit,
        Action? discard, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parent);
        var literal = parent.Replace("\\", "\\\\").Replace("'", "\\'");
        var filter = foldersOnly ? $" and mimeType = '{Route("folderType")}'" : "";
        var query = $"'{literal}' in parents{filter} and trashed = false";
        var fields = foldersOnly ? Route("listFields") : $"nextPageToken,incompleteSearch,files({Route("itemFields")})";
        var url = $"{Route("files")}?fields={fields}&q={Uri.EscapeDataString(query)}";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? token = null;
        do
        {
            var page = token == null ? url : url + "&pageToken=" + Uri.EscapeDataString(token);
            JsonDocument result;
            try { result = await FolderRequestAsync(page, access, ct); }
            catch (HttpRequestException e) when (token != null && discard != null && e.StatusCode == HttpStatusCode.BadRequest)
            {
                discard();
                discard = null;
                token = null;
                seen.Clear();
                continue;
            }
            using var reply = result;
            var root = reply.RootElement;
            foreach (var child in Children(root))
            {
                ct.ThrowIfCancellationRequested();
                var id = Value(child, "id");
                var name = Value(child, "name");
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrEmpty(name)) throw Incomplete();
                var type = Available(child) && id != parent && Parent(child) == parent ? Value(child, "mimeType") : null;
                if (foldersOnly && type != Route("folderType")) throw Incomplete();
                await emit(id, name, type ?? "", child);
            }
            if (!root.TryGetProperty("nextPageToken", out _)) break;
            var next = Value(root, "nextPageToken");
            if (string.IsNullOrWhiteSpace(next) || !seen.Add(next)) throw Incomplete();
            token = next;
        } while (true);
        ct.ThrowIfCancellationRequested();
    }

    private static JsonElement.ArrayEnumerator Children(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("incompleteSearch", out var incomplete) ||
            incomplete.ValueKind != JsonValueKind.False || !root.TryGetProperty("files", out var children) ||
            children.ValueKind != JsonValueKind.Array) throw Incomplete();
        return children.EnumerateArray();
    }

    internal static InventoryIncompleteException Incomplete() => new(Text.Get(TextKey.FolderListIncomplete), null);
}
