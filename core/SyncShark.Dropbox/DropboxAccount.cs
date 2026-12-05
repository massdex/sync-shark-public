using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>Reads the identity and optional display name supplied by Dropbox.</summary>
internal static class DropboxAccount
{
    /// <summary>Reads the opened account's identity; incomplete identity information refuses.</summary>
    internal static async Task<(string AccountId, string RootNamespaceId, string HomeNamespaceId,string? DisplayName)> ReadAsync(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        string accessToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Routes.Endpoint(DropboxProtocol.GetCurrentAccount))
        {
            Content = new StringContent("null", Encoding.UTF8, "application/json")
        };
        try { request.Headers.Authorization = new AuthenticationHeaderValue(DropboxProtocol.BearerScheme, accessToken); }
        catch (FormatException) { throw new InvalidDataException(Text.Get(TextKey.RootDropboxIdentityInvalid)); }
        using var response = await send(request, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException(Text.Get(TextKey.SignInReturnRetry), null, response.StatusCode);
        using var document = await SignInTokens.ReadJsonAsync(response, ct);
        var root = document.RootElement;
        if (!root.TryGetProperty("root_info", out var rootInfo) || rootInfo.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(Text.Get(TextKey.RootDropboxIdentityInvalid));
        return (SignInTokens.RequiredString(root, "account_id"), SignInTokens.RequiredString(rootInfo, "root_namespace_id"),
            SignInTokens.RequiredString(rootInfo, "home_namespace_id"),
            root.TryGetProperty("name",out var name) && name.ValueKind == JsonValueKind.Object && name.TryGetProperty("display_name",out var display) &&
            display.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(display.GetString()) ? display.GetString() : null);
    }
}
