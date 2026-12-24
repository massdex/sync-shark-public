using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>The Dropbox token exchange: posts a token form, reads a JSON reply and classifies a
/// provider refusal. Static helpers only, no state.</summary>
internal static class SignInTokens
{
    /// <summary>Posts a token form through the supplied sender and returns the parsed token facts
    /// and granted scopes.</summary>
    // One function: one request and its reply; the facts are read while the reply is still open.
    internal static async Task<(
        string AccessToken, string? RefreshToken, TimeSpan Lifetime, string? AccountId,
            IReadOnlyList<string> Scopes)> TokenAsync(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        IReadOnlyDictionary<string, string> form, string? connectionId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            Routes.Endpoint(DropboxProtocol.TokenPath))
        {
            Content = new FormUrlEncodedContent(form)
        };
        using var response = await send(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            if (connectionId is not null && await IsInvalidGrantAsync(response, ct))
                throw new DropboxCredentialUnavailableException(connectionId);
            throw new HttpRequestException(Text.Get(TextKey.SignInReturnRetry), null,
                response.StatusCode);
        }
        using var document = await ReadJsonAsync(response, ct);
        var root = document.RootElement;
        try
        {
            var accessToken = root.TryGetProperty(DropboxProtocol.AccessToken,
                out var access) ? access.GetString() : null;
            if (string.IsNullOrWhiteSpace(accessToken))
                throw new InvalidDataException(Text.Get(TextKey.RootDropboxIdentityInvalid));
            var refreshToken = root.TryGetProperty(DropboxProtocol.RefreshToken,
                out var refresh) ? refresh.GetString() : null;
            // DropboxOAuth.cs (0.3.95) used four hours when the provider omitted expires_in.
            var expiresIn = root.TryGetProperty(DropboxProtocol.ExpiresIn,
                out var expires) ? expires.GetInt32() : 14400;
            var accountId = root.TryGetProperty(DropboxProtocol.AccountId,
                out var account) ? account.GetString() : null;
            var scopes = root.TryGetProperty(DropboxProtocol.Scope,
                out var scope) && scope.ValueKind == JsonValueKind.String
                ? (scope.GetString() ?? string.Empty)
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                : [];
            return (accessToken, refreshToken, TimeSpan.FromSeconds(expiresIn), accountId, scopes);
        }
        catch (Exception error) when (error is InvalidOperationException or FormatException)
        {
            throw new InvalidDataException(Text.Get(TextKey.RootDropboxIdentityInvalid), error);
        }
    }

    private static string? StringValue(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? DropboxProtocol.StringValue(value) : null;

    internal static string RequiredString(JsonElement element, string name) =>
        StringValue(element, name) is { } text && !string.IsNullOrWhiteSpace(text) ? text :
            throw new InvalidDataException(Text.Get(TextKey.RootDropboxIdentityInvalid));

    internal static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response,
        CancellationToken ct)
    {
        if (response.Content is null)
            throw new InvalidDataException(Text.Get(TextKey.RootDropboxIdentityInvalid));
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        try
        {
            var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
                return document;
            document.Dispose();
            throw new InvalidDataException(Text.Get(TextKey.RootDropboxIdentityInvalid));
        }
        catch (JsonException error)
        {
            throw new InvalidDataException(Text.Get(TextKey.RootDropboxIdentityInvalid), error);
        }
    }

    private static async Task<bool> IsInvalidGrantAsync(HttpResponseMessage response,
        CancellationToken ct)
    {
        try
        {
            using var document = await ReadJsonAsync(response, ct);
            return StringValue(document.RootElement,
                DropboxProtocol.Error) == DropboxProtocol.InvalidGrant;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

}
