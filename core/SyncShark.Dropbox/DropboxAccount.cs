using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>Reads the identity and optional display name supplied by Dropbox.</summary>
internal static class DropboxAccount
{
    internal static Task<T> GetCurrentAsync<T>(Func<string, string, Task<T>> call) =>
        call(DropboxProtocol.GetCurrentAccount, "null");

    /// <summary>Reads the opened account's identity; incomplete identity information
    /// refuses.</summary>
    internal static async Task<(
        string AccountId, string RootNamespaceId, string HomeNamespaceId, string? DisplayName,
        string? AccountType)> ReadAsync(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        string accessToken, CancellationToken ct)
    {
        using var document = await GetCurrentAsync((route, argument) =>
            RequestAsync(route, argument, send, accessToken, ct));
        var root = document.RootElement;
        if (!root.TryGetProperty(DropboxProtocol.RootInfo, out var rootInfo)
            || rootInfo.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(Text.Get(TextKey.RootDropboxIdentityInvalid));
        return (SignInTokens.RequiredString(root, DropboxProtocol.AccountId),
            SignInTokens.RequiredString(rootInfo, DropboxProtocol.RootNamespaceId),
            SignInTokens.RequiredString(rootInfo, DropboxProtocol.HomeNamespaceId),
            root.TryGetProperty(DropboxProtocol.AccountName, out var name)
                && name.ValueKind == JsonValueKind.Object
                && name.TryGetProperty(DropboxProtocol.AccountDisplayName, out var display) &&
            display.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(display.GetString()) ? display.GetString() : null,
            root.TryGetProperty(DropboxProtocol.AccountType, out var type)
                && type.ValueKind == JsonValueKind.Object &&
            type.TryGetProperty(DropboxProtocol.Tag, out var tag) ? DropboxProtocol.StringValue(tag)
                : null);
    }

    internal static (ulong? Used, ulong? Total) Space(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return default;
        if (!root.TryGetProperty(DropboxProtocol.Allocation, out var allocation))
            return (Bytes(root, DropboxProtocol.Used), null);
        // users.stone: only TeamSpaceAllocation has its own "used", the use of the whole team its
        // "allocated" is shared by.
        return (Bytes(allocation, DropboxProtocol.Used) ?? Bytes(root, DropboxProtocol.Used),
            Bytes(allocation, DropboxProtocol.Allocated));
    }

    private static ulong? Bytes(JsonElement parent, string key) =>
        parent.ValueKind == JsonValueKind.Object &&
        parent.TryGetProperty(key, out var number) && number.ValueKind == JsonValueKind.Number
            && number.TryGetUInt64(out var bytes) ? bytes : null;

    private static async Task<JsonDocument> RequestAsync(string route, string argument,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        string accessToken, CancellationToken ct)
    {
        using var request = DropboxHttp.Request(route, argument, null);
        try
        {
            request.Headers.Authorization =
                new AuthenticationHeaderValue(DropboxProtocol.BearerScheme, accessToken);
        }
        catch (FormatException error)
        {
            throw new InvalidDataException(Text.Get(TextKey.RootDropboxIdentityInvalid), error);
        }
        using var response = await send(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(Text.Get(TextKey.SignInReturnRetry),
            response.StatusCode == HttpStatusCode.Unauthorized
                ? new DropboxIdentityRejectedException(TextKey.SignInReturnRetry) : null,
                response.StatusCode);
        return await SignInTokens.ReadJsonAsync(response, ct);
    }
}
