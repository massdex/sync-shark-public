using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SyncShark.Dropbox;
using SyncShark.Google;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;

namespace SyncShark.Core.Tests.Dropbox;

/// <summary>Exercises the real callback with a synthetic browser and an entirely offline provider.</summary>
internal static class GoogleSignInChecks
{
    private const string Scopes = "openid https://www.googleapis.com/auth/drive.readonly";
    private const string Desktop = """{"installed":{"client_id":"fixture-id","client_secret":"fixture-secret","token_uri":"ignored"}}""";

    public static Task Run() => Check.Within("Google authorization", async ct =>
    {
        using var pc = new Convergence.PcUser();
        Directory.CreateDirectory(pc.At("real"));
        var path = pc.At("real/desktop.json");
        await InvalidFiles(path, ct);
        await File.WriteAllTextAsync(path, Desktop, ct);
        using var catalog = EmbeddedJson.Load(typeof(DriveApi).Assembly, "SyncShark.GoogleRoutes.json");
        Check.Require(new Uri(catalog.RootElement.GetProperty("redirect").GetString()!).Port == 0,
            "The callback must ask Windows for a port");
        await BrowserOutcomes(path, ct);
        pc.Junction("", "alias", "real");
        await Verified(Path.Combine(pc.Root, "alias", "desktop.json"), ct);
    });

    internal static async Task Fails<T>(Func<Task> operation, TextKey key) where T : Exception
    {
        try { await operation(); }
        catch (T error) when (error.GetType() == typeof(T) && error.Message == Text.Get(key) && error.InnerException == null)
        {
            return;
        }
        throw new InvalidOperationException("Unexpected success or wrong failure");
    }

    private static HttpClient CountingClient(Action called, out GoogleSignIn signIn)
    {
        var http = new HttpClient(new ReplyWire((_, _) => { called(); return Json("{}"); }));
        signIn = new GoogleSignIn(new DriveApi(http));
        return http;
    }

    private static async Task InvalidFiles(string path, CancellationToken ct)
    {
        var calls = 0;
        using var http = CountingClient(() => calls++, out var signIn);
        Task Refuse(string file) => Fails<InvalidDataException>(() => signIn.AuthorizeAsync(file, null,
            _ => { calls++; throw new InvalidOperationException(); }, ct), TextKey.GoogleClientInvalid);
        foreach (var file in new[] { "desktop.json", @"\\server\share\desktop.json", @"\\.\NUL", path + ":stream", Path.GetDirectoryName(path)! })
            await Refuse(file);
        foreach (var invalid in new[] { "{", "{}", Desktop.Replace("installed", "web"), Desktop.Replace("fixture-secret", " "),
            Desktop.Replace("\"installed\"", "\"web\":{},\"installed\""), Desktop.Replace("\"client_id\"", "\"client_id\":1,\"client_id\""),
            Desktop.Replace("token_uri", "CLIENT_SECRET"), Desktop.Replace("client_secret", "missing") })
        {
            await File.WriteAllTextAsync(path, invalid, ct);
            await Refuse(path);
        }
        await Fails<InvalidDataException>(() => signIn.OpenAsync("{}", ct), TextKey.GoogleConnectAgain);
        Check.Require(calls == 0, "Invalid input reached browser or provider");
    }

    private static async Task<string> Return(Uri authorization, bool deny = false, bool retry = false)
    {
        var query = SignInChecks.Query(authorization);
        var redirect = new Uri(query["redirect_uri"]);
        Check.Require(redirect.IsLoopback && redirect.Host == "127.0.0.1" && redirect.Port > 0 &&
            redirect.Scheme == Uri.UriSchemeHttp, "No assigned loopback port");
        Task<string> Send(string path, string state) => SignInChecks.SendAsync(redirect.Port,
            $"GET {path}?{(deny ? "error=access_denied" : "code=c")}&state={state} HTTP/1.1\r\nHost: localhost\r\n\r\n");
        if (retry)
        {
            var wrong = SignInCallback.AcknowledgementPage(false);
            Check.Require((await Send("/other", query["state"])).EndsWith(wrong, StringComparison.Ordinal) &&
                (await Send(redirect.AbsolutePath, "other")).EndsWith(wrong, StringComparison.Ordinal), "Unverified return accepted");
        }
        return await Send(redirect.AbsolutePath, query["state"]);
    }

    private static async Task BrowserOutcomes(string path, CancellationToken ct)
    {
        var calls = 0;
        using var http = CountingClient(() => calls++, out var signIn);
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            await signIn.AuthorizeAsync(path, null, _ => cancelled.Cancel(), cancelled.Token);
            throw new InvalidOperationException("Cancelled browser succeeded");
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested && !ct.IsCancellationRequested) { }
        Task<string>? receipt = null;
        await Fails<InvalidOperationException>(() => signIn.AuthorizeAsync(path, null,
            uri => receipt = Return(uri, deny: true), ct), TextKey.GoogleSignInFailed);
        Check.Require((await receipt!).Contains(Text.Get(TextKey.SignInReturnDenied), StringComparison.Ordinal) &&
            calls == 0, "Cancellation or denial reached exchange");
    }

    private static async Task Verified(string path, CancellationToken ct)
    {
        Uri? browser = null;
        var subject = "first";
        var calls = new List<string>();
        Func<Task<HttpResponseMessage>> reply = () => Grant(Scopes);
        using var http = new HttpClient(new ReplyWire(async (request, token) =>
        {
            var uri = request.RequestUri!;
            calls.Add(uri.AbsolutePath);
            if (request.Method == HttpMethod.Post)
            {
                var form = SignInChecks.Fields(await request.Content!.ReadAsStringAsync(token));
                Check.Require(uri.AbsoluteUri == "https://oauth2.googleapis.com/token" && request.Headers.Authorization == null &&
                    form["client_id"] == "fixture-id" && form["client_secret"] == "fixture-secret", "Incorrect client or destination");
                if (form["grant_type"] == "authorization_code") CheckBinding(browser!, form);
                else Check.Require(form["grant_type"] == "refresh_token" && form["refresh_token"] == "fixture-refresh" &&
                    !form.ContainsKey("code"), "Wrong renewal request");
                return await reply();
            }
            Check.Require(request.Headers.Authorization?.ToString() == "Bearer fixture-access", "Missing operation bearer");
            return await (uri.GetLeftPart(UriPartial.Path) switch
            {
                "https://openidconnect.googleapis.com/v1/userinfo" => Json(JsonSerializer.Serialize(new { sub = subject })),
                "https://www.googleapis.com/drive/v3/files/root" => Json(DriveApiChecks.Root),
                "https://www.googleapis.com/drive/v3/about" => Json("""{"user":{"displayName":"Account A"}}"""),
                _ => throw new InvalidOperationException("Unexpected Google request")
            });
        }));
        var signIn = new GoogleSignIn(new DriveApi(http));
        async Task<(string Sub, string Label, string Bundle)> Connect(string? bundle)
        {
            Task<string>? receipt = null;
            var finish = await signIn.AuthorizeAsync(bundle == null ? path : null, bundle,
                uri => receipt = Return(browser = uri, retry: bundle == null), ct);
            Check.Require((await receipt!).EndsWith(SignInCallback.AcknowledgementPage(true), StringComparison.Ordinal), "Missing receipt");
            return await finish(ct);
        }
        var account = await Connect(null);
        Check.Require(account.Sub == subject && account.Label == "Account A" &&
            calls.SequenceEqual(["/token", "/v1/userinfo", "/drive/v3/files/root", "/drive/v3/about"]) &&
            !account.Bundle.Contains("fixture-access", StringComparison.Ordinal), "Sign-in returned before verification or retained access");
        File.Delete(path);
        var reconnect = await Connect(account.Bundle);
        Check.Require(reconnect.Sub == subject && reconnect.Bundle == account.Bundle, "File-free reconnect failed");
        subject = "";
        await Fails<HttpRequestException>(() => signIn.OpenAsync(account.Bundle, ct), TextKey.GoogleUnavailable);
        await Fails<InvalidDataException>(() => Connect(account.Bundle), TextKey.GoogleAccessRefused);
        foreach (var incomplete in new[] { "{}", "[]", """{"access_token":"","token_type":"Bearer"}""", """{"access_token":"fixture-access"}""" })
        {
            reply = () => Json(incomplete);
            await Fails<HttpRequestException>(() => signIn.OpenAsync(account.Bundle, ct), TextKey.GoogleUnavailable);
            await Fails<InvalidDataException>(() => Connect(account.Bundle), TextKey.GoogleAccessRefused);
        }
        reply = () => Json("""{"scope":"openid"}""");
        await Fails<InvalidDataException>(() => signIn.OpenAsync(account.Bundle, ct), TextKey.GoogleAccessRefused);
        await Refusals(signIn, account.Bundle, Connect, value => reply = value, calls, ct);
        subject = "second";
        reply = () => Json("""{"access_token":"fixture-access","token_type":"Bearer"}""");
        calls.Clear();
        var opened = await signIn.OpenAsync(account.Bundle, ct);
        Check.Require(opened == (subject, "fixture-access", TimeSpan.Zero) && calls.SequenceEqual(["/token", "/v1/userinfo"]) &&
            Connections.CreateGoogleId(opened.Sub) != Connections.CreateGoogleId(account.Sub), "Stale or unverified subject");
    }

    private static void CheckBinding(Uri browser, Dictionary<string, string> form)
    {
        var query = SignInChecks.Query(browser);
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]));
        Check.Require(browser.GetLeftPart(UriPartial.Path) == "https://accounts.google.com/o/oauth2/v2/auth" &&
            query["response_type"] == "code" && query["access_type"] == "offline" && query["prompt"] == "consent" &&
            query["client_id"] == form["client_id"] && !query.ContainsKey("client_secret") && query["scope"] == Scopes &&
            query["code_challenge_method"] == "S256" && query["code_challenge"] == Convert.ToBase64String(hash)
                .TrimEnd('=').Replace('+', '-').Replace('/', '_') && form["code"] == "c" &&
            !form.ContainsKey("refresh_token") && form["redirect_uri"] == query["redirect_uri"], "Browser and exchange are not bound");
    }

    private static Task<HttpResponseMessage> Grant(string scope, string? refresh = "fixture-refresh") =>
        Json(JsonSerializer.Serialize(new { access_token = "fixture-access", token_type = "Bearer", refresh_token = refresh, scope }));

    private static async Task Refusals(GoogleSignIn signIn, string bundle,
        Func<string?, Task<(string Sub, string Label, string Bundle)>> connect,
        Action<Func<Task<HttpResponseMessage>>> supply, List<string> calls, CancellationToken ct)
    {
        calls.Clear();
        foreach (var scope in new[] { "openid", Scopes + " extra", "" })
        {
            supply(() => Grant(scope));
            await Fails<InvalidDataException>(() => connect(bundle), TextKey.GoogleAccessRefused);
            await Fails<InvalidDataException>(() => signIn.OpenAsync(bundle, ct), TextKey.GoogleAccessRefused);
        }
        supply(() => Grant(Scopes, null));
        await Fails<InvalidDataException>(() => connect(bundle), TextKey.GoogleAccessRefused);
        supply(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"error":"invalid_grant","error_description":"private marker"}""")
        }));
        await Fails<RemoteReadStoppedException>(() => signIn.OpenAsync(bundle, ct), TextKey.GoogleReconnect);
        await Fails<InvalidOperationException>(() => connect(bundle), TextKey.GoogleSignInFailed);
        supply(() => throw new HttpRequestException("private marker"));
        await Fails<IOException>(() => connect(bundle), TextKey.GoogleSignInFailed);
        await Fails<HttpRequestException>(() => signIn.OpenAsync(bundle, ct), TextKey.GoogleUnavailable);
        Check.Require(calls.Count == 11 && calls.All(path => path == "/token"), "Retried a grant or trusted a refusal");
    }
}
