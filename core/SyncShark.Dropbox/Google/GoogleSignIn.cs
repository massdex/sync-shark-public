using System.Net;
using System.Text.Json;
using SyncShark.Dropbox;
using static SyncShark.Google.DriveApi;

namespace SyncShark.Google;

/// <summary>Verifies Google consent and identity without writing credentials or account state.</summary>
public sealed class GoogleSignIn(DriveApi api)
{
    /// <summary>Returns the exchange step for the host's bounded attempt, not the browser grant.</summary>
    public async Task<Func<CancellationToken, Task<(string Sub, string Label, string Bundle)>>> AuthorizeAsync(
        string? clientFile, string? bundle, Action<Uri> openBrowser, CancellationToken ct)
    {
        var client = await ClientAsync(clientFile, bundle, ct);
        client.Remove("refresh_token");
        ct.ThrowIfCancellationRequested();
        var (verifier, challenge, state) = SignIn.CreatePkceFlow();
        var loopback = new Uri(Route("redirect"));
        (string Code, Uri Redirect) grant;
        try
        {
            grant = await LoopbackReturn.ReceiveAsync(loopback, loopback.AbsolutePath, state, ct, redirect =>
                openBrowser(new Uri(Route("authorize") + "?response_type=code&access_type=offline&prompt=consent" +
                    "&client_id=" + Uri.EscapeDataString(client["client_id"]) + "&scope=" + Uri.EscapeDataString(Route("scope")) +
                    "&redirect_uri=" + Uri.EscapeDataString(redirect.AbsoluteUri) + "&state=" + state +
                    "&code_challenge_method=S256&code_challenge=" + challenge)));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException(Text.Get(TextKey.GoogleSignInFailed));
        }
        return token => ExchangeAsync(client, grant.Code, grant.Redirect, verifier, token);
    }

    private async Task<(string Sub, string Label, string Bundle)> ExchangeAsync(Dictionary<string, string> client,
        string code, Uri redirect, string verifier, CancellationToken ct)
    {
        var form = new Dictionary<string, string>(client)
        {
            ["grant_type"] = "authorization_code", ["code"] = code,
            ["redirect_uri"] = redirect.AbsoluteUri, ["code_verifier"] = verifier
        };
        using var reply = await TokenAsync(form, ct);
        var access = Access(reply.RootElement);
        RequireScope(reply.RootElement);
        var refresh = Credential(reply.RootElement, "refresh_token");
        var sub = await SubjectAsync(access, ct);
        await api.ResolveAsync(access, "", ct);
        var account = await api.AccountAsync(access, ct);
        ct.ThrowIfCancellationRequested();
        return (sub, account.Label, JsonSerializer.Serialize(new Dictionary<string, string>(client)
        {
            ["refresh_token"] = refresh
        }));
    }

    /// <summary>Refreshes once and returns the authenticated subject for the host's account ID check, and how long Google says the access lasts: no time when it does not say.</summary>
    public async Task<(string Sub, string Access, TimeSpan Lifetime)> OpenAsync(string bundle, CancellationToken ct)
    {
        var form = await ClientAsync(null, bundle, ct);
        form["grant_type"] = "refresh_token";
        using var reply = await TokenAsync(form, ct);
        var token = reply.RootElement;
        if (token.ValueKind == JsonValueKind.Object && token.TryGetProperty("scope", out _)) RequireScope(token);
        try
        {
            var access = Access(token);
            var lifetime = token.TryGetProperty("expires_in", out var seconds) && seconds.ValueKind == JsonValueKind.Number &&
                seconds.TryGetInt32(out var lasts) ? TimeSpan.FromSeconds(lasts) : TimeSpan.Zero;
            return (await SubjectAsync(access, ct), access, lifetime);
        }
        catch (InvalidDataException)
        {
            // Google took the saved sign-in; an answer without a needed field proves no loss of it, no more than one that cannot be read.
            throw new HttpRequestException(Text.Get(TextKey.GoogleUnavailable), null, HttpStatusCode.OK);
        }
    }

    private async Task<JsonDocument> TokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        try { return await api.SendAsync(Route("token"), null, ct, form); }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.BadRequest or
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new InvalidOperationException(Text.Get(TextKey.GoogleSignInFailed));
        }
        catch (HttpRequestException) when (form.ContainsKey("code"))
        {
            // A lost reply does not prove the one-use grant was never exchanged.
            throw new IOException(Text.Get(TextKey.GoogleSignInFailed));
        }
    }

    private static string Credential(JsonElement obj, string key)
    {
        var value = Required(obj, key);
        return value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))
            ? throw new InvalidDataException(Text.Get(TextKey.GoogleAccessRefused)) : value;
    }

    private static string Access(JsonElement token)
    {
        var access = Credential(token, "access_token");
        if (!string.Equals(Value(token, "token_type"), "Bearer", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Text.Get(TextKey.GoogleAccessRefused));
        return access;
    }

    private static void RequireScope(JsonElement token)
    {
        var granted = Required(token, "scope").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!granted.ToHashSet(StringComparer.Ordinal).SetEquals(Route("scope").Split(' ')))
            throw new InvalidDataException(Text.Get(TextKey.GoogleAccessRefused));
    }

    private async Task<string> SubjectAsync(string access, CancellationToken ct)
    {
        using var reply = await api.SendAsync(Route("userInfo"), access, ct);
        var sub = Credential(reply.RootElement, "sub");
        ct.ThrowIfCancellationRequested();
        return sub;
    }

    private static async Task<Dictionary<string, string>> ClientAsync(string? file, string? bundle, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if ((file == null) == (bundle == null)) throw new InvalidDataException();
            using var document = file == null ? JsonDocument.Parse(bundle!, Strict) : await InstalledAsync(file, ct);
            var root = document.RootElement;
            if (file != null)
            {
                if (root.EnumerateObject().Count() != 1) throw new InvalidDataException();
                root = root.GetProperty("installed");
            }
            var client = new Dictionary<string, string>();
            foreach (var field in root.EnumerateObject())
            {
                if (field.Name is "client_id" or "client_secret" || file == null && field.Name == "refresh_token")
                    client.Add(field.Name, Credential(root, field.Name));
                else if (file == null || field.Name.Equals("client_id", StringComparison.OrdinalIgnoreCase) ||
                    field.Name.Equals("client_secret", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            }
            if (!client.ContainsKey("client_id") || !client.ContainsKey("client_secret") ||
                file == null && !client.ContainsKey("refresh_token"))
                throw new InvalidDataException();
            return client;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            ct.ThrowIfCancellationRequested();
            throw new InvalidDataException(Text.Get(file == null ? TextKey.GoogleConnectAgain : TextKey.GoogleClientInvalid));
        }
    }

    private static async Task<JsonDocument> InstalledAsync(string file, CancellationToken ct)
    {
        var root = Path.GetPathRoot(file)!;
        if (!Path.IsPathFullyQualified(file) || !char.IsAsciiLetter(file[0]) ||
            !file[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]).All(WindowsNames.IsWindowsName) ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException();
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
            options: FileOptions.Asynchronous, bufferSize: 0);
        return await JsonDocument.ParseAsync(stream, Strict, ct);
    }
}
