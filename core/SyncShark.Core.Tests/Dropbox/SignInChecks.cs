using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SyncShark.Core.Tests.Harness;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Dropbox;

/// <summary>Contract checks for SignIn: PKCE and authorization construction from the endpoint data,
/// loopback-return verification and its receipt/retry pages, the granted-scope envelope, the
/// one-flow bounded attempt that frees the gate for a retry, and disconnect removal of the legacy
/// credential only for its proven owner.</summary>
internal static class SignInChecks
{
    private const string FixtureAccount = "acct-grant";
    // The bound of an attempt. Any length serves: the clock of these checks moves only when they
    // move it.
    private static readonly TimeSpan Bound = TimeSpan.FromMinutes(1);
    private const string AccountReply =
        """{"account_id":"acct-grant","root_info":{"root_namespace_id":"root-a","home_namespace_id":"home-a"}}""";

    internal sealed class FakeAuthorizer(string account) : SignIn.IAuthorizer
    {
        public Task<(
            string AccessToken, string? RefreshToken, DateTime ExpiresUtc, string? AccountId,
            IReadOnlyList<string> Scopes)>
            AuthorizeAsync(DropboxApi api, CancellationToken ct)
        {
            Check.Require(ct.CanBeCanceled, "unbounded authorization");
            return Task.FromResult<(
                string AccessToken, string? RefreshToken, DateTime ExpiresUtc, string? AccountId,
                IReadOnlyList<string> Scopes)>(
                ("fixture-access", "fixture-refresh", DateTime.MaxValue, account,
                    SignIn.RequiredScopes));
        }
    }

    private static DropboxApi Wired(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) =>
        DropboxProviderChecks.BoundApi(new HttpClient(new DropboxProviderChecks.ReplyWire(reply)),
            TimeProvider.System);

    private static async Task VerifiedRoundTripAsync()
    {
        var vault = new CredentialStoreChecks.Vault();
        var store = vault.Store();
        const string account = "fixture-account";
        var id = Connections.CreateConnectionId(account);
        store.Save(id, "prior");
        var calls = new List<string>();
        bool grant = false, mismatch = false;
        Uri? authorization = null;
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire(async (request, ct) =>
        {
            if (request.RequestUri == Routes.Endpoint("oauth2/token"))
            {
                calls.Add("exchange");
                var form = Fields(await request.Content!.ReadAsStringAsync(ct));
                if (form["grant_type"] == "authorization_code")
                {
                    var query = Query(authorization!);
                    var hash = SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]));
                    Check.Require(form["code"] == "c"
                        && form["redirect_uri"] == query["redirect_uri"]
                        && query["code_challenge_method"] == "S256" &&
                        query["code_challenge"] == Convert.ToBase64String(hash).TrimEnd('=')
                            .Replace('+', '-').Replace('/', '_'),
                            "incorrect PKCE or redirect binding");
                }
                else
                    Check.Require(form["grant_type"] == "refresh_token"
                        && form["refresh_token"] == "fixture-refresh", "refresh form");
                return await DropboxProviderChecks.Json(JsonSerializer.Serialize(new
                {
                    access_token = "fixture-access",
                    refresh_token = "fixture-refresh",
                    scope = string.Join(' ', grant ? SignIn.RequiredScopes
                        : SignIn.RequiredScopes.Skip(1)),
                    account_id = mismatch ? "fixture-other" : account
                }));
            }
            DropboxProviderChecks.CheckAccountRequest(request, "fixture-access");
            Check.Require(await request.Content!.ReadAsStringAsync(ct) == "null",
                "Incorrect account RPC body");
            calls.Add("identity");
            return await DropboxProviderChecks.Json(JsonSerializer.Serialize(new
            {
                account_id = account,
                root_info = new
                {
                    root_namespace_id = "root",
                    home_namespace_id = "home"
                }
            }));
        }));
        var api = DropboxProviderChecks.BoundApi(http, TimeProvider.System);
        // The host's admission saves the credential, so an unverified account must never reach it.
        Task<(string Id, string Account, string Root, string Home)> Connect(
            SignIn.IAuthorizer authorizer) =>
            new SignIn(authorizer).PrepareAccountAsync(api, default,
                (connection, verified, root, home, _, refresh, _) =>
            {
                store.Save(connection, refresh);
                return Task.FromResult((connection, verified, root, home));
            });
        foreach (var outcome in new[] { "partial", "mismatch", "accepted" })
        {
            grant = outcome != "partial";
            mismatch = outcome == "mismatch";
            calls.Clear();
            var browser = new LoopbackBrowser();
            try
            {
                var result = await DropboxProviderChecks.Arrived("the end of the sign-in",
                    Connect(new SignInCallback(uri =>
                    { authorization = uri; browser.Open(uri); })));
                Check.Require(outcome == "accepted" && result == (id, account, "root", "home"),
                    "accepted wrong identity or scope");
            }
            catch (InvalidDataException error)
                when (outcome != "accepted" && error.Message == Text.Get(grant
                ? TextKey.RootDropboxIdentityInvalid : TextKey.SignInReturnRetry)) { }
            Check.Require((await browser.Receipt!)
                .EndsWith(SignInCallback.AcknowledgementPage(true), StringComparison.Ordinal),
                "browser receipt");
            Check.Require(calls.SequenceEqual(grant ? new[] { "exchange", "identity" }
                : new[] { "exchange" }) &&
                store.ReadOwn(id) == (outcome == "accepted" ? "fixture-refresh" : "prior"),
                    "credential saved before verification");
        }
        store.Remove(id);
        calls.Clear();
        var portable = await Connect(new FakeAuthorizer(account));
        Check.Require(portable.Id == id && store.ReadOwn(id) == "fixture-refresh"
            && calls.SequenceEqual(new[] { "identity" }),
            "platform grant was re-exchanged or not admitted");
        var source = SignIn.AccessTokenSource(api, store, id, account, "root", "home");
        calls.Clear();
        Check.Require(await source.GetAccessTokenAsync(default) == "fixture-access"
            && await source.GetAccessTokenAsync(default) == "fixture-access"
            && calls.SequenceEqual(new[] { "exchange", "identity" }),
            "verified refresh was not cached");
        var wrong = SignIn.AccessTokenSource(api, store, id, account, "other-root",
            "home");
        try
        {
            await wrong.GetAccessTokenAsync(default);
            throw new InvalidDataException("accepted wrong refresh namespace");
        }
        catch (RemoteReadStoppedException e) when (e.Cause.ToString() == "AccountMoved") { }
        vault.Put(CredentialStore.RegisteredTarget, "legacy-fixture");
        await Disconnect((_, _) => { store.Save(id,
            "reconnected"); return Task.FromResult(("another", "root", "home")); }, store, id,
            default);
        Check.Require(store.ReadOwn(id) == "reconnected" && store.ReadLegacy() == "legacy-fixture",
            "removed a replacement or unrelated legacy credential");
        await Disconnect((_, _) => Task.FromResult((account, "root", "home")), store, id, default);
        Check.Require(store.ReadOwn(id) == null && store.ReadLegacy() == null,
            "verified disconnect kept credential");
    }

    internal static Dictionary<string, string> Fields(string query) =>
        query.TrimStart('?').Split('&').Select(p => p.Split('=', 2))
        .ToDictionary(p => WebUtility.UrlDecode(p[0]), p =>
            WebUtility.UrlDecode(p[1]), StringComparer.Ordinal);

    public static async Task RetainedIdentityGuardAsync()
    {
        var vault = new CredentialStoreChecks.Vault();
        var store = vault.Store();
        var id = Connections.CreateConnectionId(FixtureAccount);
        var other = Connections.CreateConnectionId("acct-other");
        Check.Require(store.ReadOwn(id) is null && store.ReadOwn(other) is null,
            "A synthetic identity fixture is occupied");
        try
        {
            store.Save(id, "retained");
            store.Save(other, "unrelated");
            foreach (var (account, root, home) in new[] { ("acct-other", "root-a", "home-a"),
                (FixtureAccount, "different", "home-a"), (FixtureAccount, "root-a", "different") })
            {
                var calls = 0;
                Task<HttpResponseMessage> Reply(HttpRequestMessage _, CancellationToken __) =>
                    Task.FromResult(JsonReply(++calls == 1 ? ValidTokenReply : AccountReply));
                var rejected = false;
                try
                {
                    await SignIn.AccessTokenSource(Wired(Reply), store, id, account, root, home)
                        .GetAccessTokenAsync(default);
                }
                catch (InvalidOperationException error)
                    when (error.Message == Text.Get(TextKey.RootDropboxScopeChanged))
                {
                    rejected = account != FixtureAccount;
                }
                catch (RemoteReadStoppedException error)
                    when (error.Cause.ToString() == "AccountMoved")
                {
                    // The same account in another space: its pairs stop.
                    rejected = account == FixtureAccount;
                }
                Check.Require(rejected && calls == 2 && store.ReadOwn(id) == "retained"
                    && store.ReadOwn(other) == "unrelated",
                    "Retained identity mismatch supplied access or changed a credential");
            }
        }
        finally
        {
            store.Remove(id);
            store.Remove(other);
        }
    }

    public static async Task ContradictoryRefreshAsync()
    {
        var vault = new CredentialStoreChecks.Vault();
        var store = vault.Store();
        var id = Connections.CreateConnectionId(FixtureAccount);
        Check.Require(store.ReadOwn(id) is null, "The synthetic refresh fixture is occupied");
        try
        {
            store.Save(id, "before");
            var held = new TaskCompletionSource<HttpResponseMessage>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            Task<HttpResponseMessage> Reply(HttpRequestMessage _, CancellationToken __) =>
                ++calls == 1
                ? Task.FromResult(
                    JsonReply("""{"access_token":"access","account_id":"acct-other"}"""))
                    : held.Task;
            var pending = SignIn.AccessTokenSource(Wired(Reply), store, id, FixtureAccount, "root-a",
                "home-a").GetAccessTokenAsync(default);
            store.Save(id, "reconnected");
            held.SetResult(JsonReply(AccountReply));
            var rejected = false;
            try
            {
                await DropboxProviderChecks.Arrived("the refused token", pending.AsTask());
            }
            catch (InvalidDataException error)
                when (error.Message == Text.Get(TextKey.RootDropboxIdentityInvalid))
            {
                rejected = true;
            }
            Check.Require(rejected && calls == 2 && store.ReadOwn(id) == "reconnected",
                "Contradictory refresh supplied access or removed a later credential");
        }
        finally
        {
            store.Remove(id);
        }
    }

    private static async Task RejectedBearerAsync(bool passthrough)
    {
        var store = new CredentialStoreChecks.Vault().Store();
        var id = Connections.CreateConnectionId(FixtureAccount);
        store.Save(id, "retained");
        var held = new TaskCompletionSource<HttpResponseMessage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int refreshes = 0, verified = 0, requests = 0, polls = 0;
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((request, _) =>
        {
            if (request.RequestUri == Routes.Endpoint("oauth2/token"))
                return DropboxProviderChecks.Json(JsonSerializer.Serialize(new
                {
                    access_token = ++refreshes == 1 ? "A" : "B"
                }));
            var bearer = request.Headers.Authorization?.Parameter;
            if (Routes.NameOf(request.RequestUri) == DropboxProtocol.GetCurrentAccount)
            {
                Check.Require(bearer == (++verified == 1 ? "A" : "B"),
                    "Wrong identity verification");
                return DropboxProviderChecks.Json(AccountReply);
            }
            if (Routes.NameOf(request.RequestUri) == DropboxProtocol.ListFolderLongpoll)
            {
                Check.Require(bearer == null, "Longpoll carried authorization");
                // A feed read retries its refusal; the anonymous 401 must still leave the token
                // cache alone.
                return ++polls == 1 ? Task.FromResult(
                    new HttpResponseMessage(HttpStatusCode.Unauthorized))
                    : DropboxProviderChecks.Json("""{"changes":false}""");
            }
            if (++requests == 1)
            {
                Check.Require(bearer == "A", "Wrong initial bearer");
                entered.SetResult();
                return held.Task;
            }
            if (bearer == "A")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            Check.Require(bearer == "B", "Missing refreshed bearer");
            return DropboxProviderChecks.Json(DropboxProviderChecks.FolderReply);
        }));
        var api = DropboxProviderChecks.BoundApi(http, TimeProvider.System);
        var bound = api.CreateAccountScope(new Loop.RepairChecks.Log(),
            SignIn.AccessTokenSource(api, store, id, FixtureAccount, "root-a", "home-a"),
            "root-a");
        var provider = DropboxProviderChecks.Provider(bound);
        Task Call() => provider.ReadOneAsync("/File", default);
        static async Task Rejected(Task call)
        {
            try
            {
                await call;
                throw new InvalidDataException("Rejected request was replayed or accepted");
            }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized) { }
        }
        var delayed = Call();
        await Check.Within("the first request", async ct =>
            await await Task.WhenAny(entered.Task, delayed).WaitAsync(ct));
        if (passthrough)
        {
            var raw = await provider.CallRouteAsync(DropboxProtocol.GetMetadata, "{}", null, 0,
                null, default);
            Check.Require(raw.Outcome != Outcome.Done
                && JsonSerializer.SerializeToElement(raw.Value).GetProperty("status")
                .GetInt32() == 401, "raw 401 was lost or replayed");
        }
        else
            await Rejected(Call());
        await Call();
        held.SetResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        await Rejected(delayed);
        await provider.WaitForChangeAsync("cursor", default);
        await Call();
        Check.Require(polls == 2 && requests == 4 && refreshes == 2 && verified == 2,
            "Stale or anonymous refusal disturbed the verified cache");
    }

    // What went wrong stays with the refusal: the port another program holds, the unreadable reply,
    // the refused space lookup.
    private static async Task CausesAsync()
    {
        using (var holder = new TcpListener(IPAddress.Loopback, 0))
        {
            holder.Start();
            var taken = new UriBuilder(SignIn.RedirectUri) { Port =
                ((IPEndPoint)holder.LocalEndpoint).Port }.Uri;
            try
            {
                await SignInCallback.ReceiveCallbackAsync(taken, taken.AbsolutePath, "s", default);
                throw new InvalidDataException("A taken port was shared");
            }
            catch (InvalidOperationException error)
                when (error.InnerException
                is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse
                or SocketError.AccessDenied }) { }
        }
        var id = Connections.CreateConnectionId(FixtureAccount);
        foreach (var (reply, cause) in new[] { ("{", typeof(JsonException)),
            ("""{"access_token":1}""", typeof(InvalidOperationException)) })
        {
            try
            {
                await SignIn.OpenIdentityAsync((_, _) =>
                    Task.FromResult(JsonReply(reply)), id, "fixture", default);
                throw new InvalidDataException("An unreadable token was accepted");
            }
            catch (InvalidDataException error)
                when (cause.IsInstanceOfType(error.InnerException)) { }
        }
        var store = new CredentialStoreChecks.Vault().Store();
        store.Save(id, "retained");
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((request, _) =>
            request.RequestUri == Routes.Endpoint("oauth2/token")
                ? DropboxProviderChecks.Json(ValidTokenReply) :
            Routes.NameOf(request.RequestUri) == DropboxProtocol.GetCurrentAccount
                ? DropboxProviderChecks.Json(AccountReply) :
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden) { Content =
                new StringContent("""{"error_summary":"no_permission/"}""") })));
        var lines = new List<string>();
        var facts = await SignIn.AccountFactsAsync(
            DropboxProviderChecks.BoundApi(http, TimeProvider.System), new Lines(lines), store, id,
            default);
        Check.Require(facts.Used == null && lines.Single() is var line
            && line.Contains(DropboxProtocol.GetSpaceUsage, StringComparison.Ordinal) &&
            line.Contains("no_permission/", StringComparison.Ordinal),
                "A refused space lookup did not log its step and reason");
    }

    private sealed class Lines(List<string> lines) : ILog
    {
        public void Line(string text) => lines.Add(text);
    }

    private sealed class SetClock : TimeProvider
    {
        internal DateTimeOffset Now = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // A token ends by the module's clock, at the composed margin before the provider's lifetime.
    private static async Task TokenLifetimeAsync(TimeSpan exchange, TimeSpan accountRead)
    {
        var store = new CredentialStoreChecks.Vault().Store();
        var id = Connections.CreateConnectionId(FixtureAccount);
        store.Save(id, "retained");
        var clock = new SetClock();
        var exchanges = 0;
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((request, _) =>
        {
            if (request.RequestUri != Routes.Endpoint("oauth2/token"))
            {
                clock.Now += accountRead;
                return DropboxProviderChecks.Json(AccountReply);
            }
            exchanges++;
            clock.Now += exchange;
            return DropboxProviderChecks.Json("""{"access_token":"fixture","expires_in":3600}""");
        }));
        var api = new DropboxApi(http, clock, SettingsParser.Load() with
        {
            TokenRefreshMarginMinutes = 10
        }, new Loop.RepairChecks.Log());
        var source = SignIn.AccessTokenSource(api, store, id, FixtureAccount, "root-a", "home-a");
        async Task Expect(int count, string message)
        {
            await source.GetAccessTokenAsync(default);
            Check.Require(exchanges == count, message);
        }
        await Expect(1, "The first token was not fetched");
        clock.Now += TimeSpan.FromMinutes(49) - accountRead;
        await Expect(1, "A usable token was fetched again");
        clock.Now += TimeSpan.FromMinutes(1);
        await Expect(2, "An ending token was kept");
    }

    // Its life runs from its receipt: the account read that follows uses some of it.
    internal static Task SlowVerification() =>
        TokenLifetimeAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(20));

    // Used and total are of the same thing: a member's own use, or the whole team's.
    private static async Task SpaceFactsAsync()
    {
        var store = new CredentialStoreChecks.Vault().Store();
        var id = Connections.CreateConnectionId(FixtureAccount);
        store.Save(id, "retained");
        foreach (var (space, used, total) in new (string, ulong?, ulong?)[] {
            ("""{"used":3,"allocation":{".tag":"individual","allocated":100}}""", 3, 100),
            ("""{"used":3,"allocation":{".tag":"team","used":990,"allocated":1000}}""", 990, 1000),
            ("""{"used":3}""", 3, null) })
        {
            using var http = new HttpClient(
                new DropboxProviderChecks.ReplyWire((request, _) => DropboxProviderChecks.Json(
                request.RequestUri == Routes.Endpoint("oauth2/token") ? ValidTokenReply :
                Routes.NameOf(request.RequestUri) == DropboxProtocol.GetCurrentAccount
                    ? AccountReply : space)));
            var facts = await SignIn.AccountFactsAsync(
                DropboxProviderChecks.BoundApi(http, TimeProvider.System),
                new Loop.RepairChecks.Log(), store, id, default);
            Check.Require((facts.Used, facts.Total) == (used, total),
                "Used and total space describe different things: " + space);
        }
    }

    private static HttpResponseMessage JsonReply(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body) };

    public static async Task Run()
    {
        await VerifiedRoundTripAsync();
        await SignInChecks.RetainedIdentityGuardAsync();
        await SignInChecks.ContradictoryRefreshAsync();
        await RejectedBearerAsync(false);
        await RejectedBearerAsync(true);
        await SpaceFactsAsync();
        await TokenLifetimeAsync(TimeSpan.Zero, TimeSpan.Zero);
        await CausesAsync();
        await Check.Within("the return beside an idle connection", IdlePreconnectAsync);
        await Check.Within("the return with long headers", CallbackFramingAsync);
        await SignInChecks.LargeProviderReplyAsync();
        await SignInChecks.UnrelatedCredentialAsync();
        await SignInChecks.MalformedAccountDisconnectAsync();
        var (verifier, challenge, state) = SignIn.CreatePkceFlow();
        Check.Require(verifier.Length >= 43
            && challenge == Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            "PKCE challenge is not the S256 verifier hash");
        var fresh = SignIn.CreatePkceFlow();
        Check.Require(fresh.Verifier != verifier && fresh.State != state && fresh.State.Length > 0
            && state != verifier && fresh.State != fresh.Verifier,
            "A flow reused its verifier as state or repeated a value across flows");

        var authorization = Query(SignIn.BuildAuthorizationUri(SignIn.ClientId,
            SignIn.RedirectUri, challenge, state));
        Check.Require(authorization["response_type"] == "code"
            && authorization["code_challenge"] == challenge &&
                      authorization["code_challenge_method"] == "S256"
                          && authorization["state"] == state &&
                      authorization["token_access_type"] == "offline",
                          "Authorization parameters were lost");
        Check.Require(authorization["client_id"] == SignIn.ClientId &&
                      authorization["redirect_uri"] == SignIn.RedirectUri.AbsoluteUri,
                          "Client or redirect was lost");
        Check.Require(SignIn.RequiredScopes.All(scope =>
            authorization["scope"].Split(' ').Contains(scope)),
            "The full-account scope envelope was lost");

        Check.Require(SignInCallback.AcknowledgementPage(true)
            .Contains($"d=\"{BrandMark.FinPath}\"", StringComparison.Ordinal),
            "The return page did not render the shared fin outline");
        Check.Require(SignInCallback.AcknowledgementPage(true)
            .Contains($"d=\"{BrandMark.WavePath}\"", StringComparison.Ordinal),
            "The return page did not render the shared wave outline");
        var received = Text.Get(TextKey.SignInReturnReceived);
        var retry = Text.Get(TextKey.SignInReturnInvalid);
        Check.Require(SignInCallback.AcknowledgementPage(received: true)
            .Contains(received, StringComparison.Ordinal) &&
                      !SignInCallback.AcknowledgementPage(received: true)
                          .Contains(retry, StringComparison.Ordinal),
            "Receipt page used the wrong copy");
        Check.Require(SignInCallback.AcknowledgementPage(received: false)
            .Contains(retry, StringComparison.Ordinal) &&
                      !SignInCallback.AcknowledgementPage(received: false)
                          .Contains(received, StringComparison.Ordinal),
            "Retry page used the wrong copy");
        Check.Require(!SignInCallback.AcknowledgementPage(received: true)
            .Contains("abc", StringComparison.Ordinal) &&
                      !SignInCallback.AcknowledgementPage(received: true)
                          .Contains(state, StringComparison.Ordinal),
            "The receipt page reflected a callback value");

        Check.Require(SignIn.GrantAccepted(SignIn.RequiredScopes),
            "The registered grant envelope was rejected");
        Check.Require(SignIn.GrantAccepted(SignIn.RequiredScopes.Reverse()),
            "The grant check was order-sensitive");
        Check.Require(!SignIn.GrantAccepted(
            SignIn.RequiredScopes.Take(SignIn.RequiredScopes.Count - 1)),
            "A reduced grant was accepted");
        Check.Require(!SignIn.GrantAccepted(SignIn.RequiredScopes.Append("extra.scope")),
            "An extra grant was accepted");
        Check.Require(!SignIn.GrantAccepted(Array.Empty<string>()), "An empty grant was accepted");

        var failures = new List<string>();
        foreach (var receipt in new[] { true, false })
        {
            var page = SignInCallback.AcknowledgementPage(receipt);
            var body = page[(page.IndexOf("<body>", StringComparison.Ordinal) + "<body>".Length)..];
            if (!body.Contains(">Sync Shark<", StringComparison.Ordinal))
                failures.Add(receipt ? "Receipt body did not identify Sync Shark"
                    : "Retry body did not identify Sync Shark");
        }
        await BoundedAttemptAsync(failures);
        await DisconnectOwnershipAsync(failures);
        Check.Require(failures.Count == 0, string.Join("; ", failures));
        await HeldExchangeAsync();
        var port = await AbandonedReturnAsync();
        await MalformedRequestsAsync(port);
    }

    private static async Task BoundedAttemptAsync(List<string> failures)
    {
        var clock = new FakeTimeProvider();
        // No time runs against the attempt while the person is on the page: the bound covers only
        // the app's own work after it.
        var slow = await SignInAttempt.RunAuthorizationAttemptAsync(CancellationToken.None, Bound,
            person => Task.FromResult(!clock.AdvanceToNextTimer()
                && !person.IsCancellationRequested), (untimed, _) =>
                Task.FromResult(untimed), clock);
        if (!slow)
            failures.Add("The authorization bound counted the person's time on the Dropbox page");
        var began = clock.GetTimestamp();
        var stalled = SignInAttempt.RunAuthorizationAttemptAsync(CancellationToken.None, Bound, _ =>
            Task.FromResult(0), async (_, own) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, own);
            return "unreachable";
        }, clock);
        if (!await EndsOnBoundAsync(stalled, clock) || clock.GetElapsedTime(began) != Bound)
            failures.Add("The authorization bound did not end stalled app work with its timeout reason");
        Check.Require(await SignInAttempt.RunAuthorizationAttemptAsync(CancellationToken.None,
            Bound,
                _ => Task.FromResult("ok"), (grant, _) => Task.FromResult(grant), clock) == "ok",
                    "The gate was not released after a timed-out attempt");
    }

    private static async Task<bool> EndsOnBoundAsync(Task attempt,
        FakeTimeProvider clock)
    {
        if (attempt.IsCompleted || !clock.AdvanceToNextTimer())
            return false;
        try
        {
            await Check.Within("the end of the bounded attempt", ct => attempt.WaitAsync(ct));
            return false;
        }
        catch (SignInFailedException error) when (error.Cause == TextKey.SignInTimedOut)
        {
            return true;
        }
    }

    private static Task<string> ReturnAttemptAsync(Uri redirect, string state,
        Action? listening = null) =>
        SignInAttempt.RunAuthorizationAttemptAsync(CancellationToken.None, Bound,
            attempt => SignInCallback.ReceiveCallbackAsync(redirect, redirect.AbsolutePath, state,
                attempt, listening), (code, _) => Task.FromResult(code),
            new FakeTimeProvider());

    private static Task<string> Returned(Task<string> attempt) =>
        DropboxProviderChecks.Arrived("the return of the browser", attempt);

    // After the verified return the Windows code exchange is the app's own work: a held exchange
    // ends on the bound.
    private static async Task HeldExchangeAsync()
    {
        var exchanging = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire(async (_, ct) =>
        {
            exchanging.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("unreachable");
        }));
        var clock = new FakeTimeProvider();
        var api = DropboxProviderChecks.BoundApi(http, clock);
        var browser = new LoopbackBrowser();
        var held = SignInAttempt.RunAuthorizationAttemptAsync(CancellationToken.None, Bound,
            attempt => new SignInCallback(browser.Open).AuthorizeAsync(api, attempt), (grant, _) =>
                Task.FromResult(grant), clock);
        await Check.Within("the token exchange", async ct =>
            await await Task.WhenAny(exchanging.Task, held).WaitAsync(ct));
        var timedOut = await EndsOnBoundAsync(held, clock);
        Check.Require(timedOut && (await browser.Receipt!).EndsWith(
            SignInCallback.AcknowledgementPage(true), StringComparison.Ordinal),
            "A held token exchange after a verified return was not bounded");
    }

    private static async Task<int> AbandonedReturnAsync()
    {
        var port = FreePort();
        var redirect = new Uri("http://127.0.0.1:" + port + "/oauth/dropbox/callback/");
        var path = redirect.AbsolutePath;
        // An abandoned page is never timed out; the next attempt replaces it and frees the fixed
        // callback port.
        var abandoned = ReturnAttemptAsync(redirect, "state-first");
        var state = "state-second";
        var listening = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = ReturnAttemptAsync(redirect, state, listening.SetResult);
        var replaced = false;
        try
        {
            await DropboxProviderChecks.Arrived("the end of the replaced attempt", abandoned);
        }
        catch (SignInFailedException error) when (error.Cause == TextKey.SignInReplaced)
        {
            replaced = true;
        }
        Check.Require(replaced, "An abandoned browser return was not replaced by the next attempt");
        await Check.Within("the next attempt's callback port", ct => listening.Task.WaitAsync(ct));
        // The replaced attempt's tab completing late gets the retry page and must not settle the
        // current attempt.
        var late = await SendAsync(port,
            "GET " + path + "?code=old&state=state-first HTTP/1.1\r\nHost: localhost\r\n\r\n");
        Check.Require(late.EndsWith(SignInCallback.AcknowledgementPage(false),
            StringComparison.Ordinal) && !pending.IsCompleted,
            "A replaced attempt's late return settled the current attempt");
        var page = await SendBytesAsync(port,
            "GET " + path + "?code=abc&state=" + Uri.EscapeDataString(state)
            + " HTTP/1.1\r\nHost: localhost\r\n\r\n");
        Check.Require(await Returned(pending) == "abc", "A retry after an abandoned return did not complete");
        var length = Encoding.UTF8.GetByteCount(SignInCallback.AcknowledgementPage(true));
        var html = SignInCallback.AcknowledgementPage(true);
        var css = html.Split("<style>", StringSplitOptions.None)[1].Split("</style>",
            StringSplitOptions.None)[0];
        var styleHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(css)));
        var header = Encoding.ASCII.GetBytes(
            FormattableString.Invariant($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {length}\r\nConnection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'none'; style-src 'sha256-{styleHash}'; frame-ancestors 'none'\r\n\r\n"));
        Check.Require(page.Length == header.Length + length
            && page.AsSpan(0, header.Length).SequenceEqual(header), "Receipt header bytes changed");
        Check.Require(Encoding.UTF8.GetString(page)
            .Contains(Text.Get(TextKey.SignInReturnReceived), StringComparison.Ordinal),
            "A verified return did not serve the receipt copy");
        return port;
    }

    private static async Task IdlePreconnectAsync(CancellationToken ct)
    {
        var port = FreePort();
        var redirect = new UriBuilder(SignIn.RedirectUri) { Port = port }.Uri;
        var pending = SignInCallback.ReceiveCallbackAsync(redirect, redirect.AbsolutePath, "s", ct);
        using var idle = new TcpClient();
        await idle.ConnectAsync(IPAddress.Loopback, port, ct);
        var retry = await SendAsync(port, "GET /favicon.ico HTTP/1.1\r\n\r\n").WaitAsync(ct);
        Check.Require(retry.Contains(Text.Get(TextKey.SignInReturnInvalid),
            StringComparison.Ordinal),
            "A request for a different path did not receive the retry page");
        await SendAsync(port, "GET " + redirect.AbsolutePath + "?code=c&state=s HTTP/1.1\r\n\r\n")
            .WaitAsync(ct);
        Check.Require(await pending == "c", "Idle preconnect blocked the callback");
    }

    public static async Task LargeProviderReplyAsync()
    {
        var padding = new string(' ', 1024 * 1024);
        var calls = 0;
        Task<HttpResponseMessage> Reply(HttpRequestMessage _, CancellationToken __) =>
            Task.FromResult(JsonReply(padding + (++calls == 1 ? ValidTokenReply : AccountReply)));
        var identity = await SignIn.OpenIdentityAsync(Reply,
            Connections.CreateConnectionId(FixtureAccount), "fixture", default);
        Check.Require(calls == 2 && identity.AccountId == FixtureAccount,
            "A valid provider reply was rejected for its size");
    }

    private static async Task CallbackFramingAsync(CancellationToken ct)
    {
        var port = FreePort();
        var redirect = new UriBuilder(SignIn.RedirectUri) { Port = port }.Uri;
        var prefix = "GET " + redirect.AbsolutePath + "?state=s&code=";
        const string version = " HTTP/1.1";
        // RFC 9112 section 3 recommends support for at least 8000 octets; it does not cap longer
        // targets.
        var code = new string('a', 8000);
        var pending = SignInCallback.ReceiveCallbackAsync(redirect, redirect.AbsolutePath, "s", ct);
        var refused = await SendAsync(port,
            prefix + new string('a', ushort.MaxValue) + version + "\r\n\r\n").WaitAsync(ct);
        Check.Require(refused.EndsWith(SignInCallback.AcknowledgementPage(false),
            StringComparison.Ordinal), "A target beyond the platform URI length was accepted");
        var headers = string.Concat(Enumerable.Repeat("Cookie: key=" + new string('a', 4000)
            + "\r\n", 75));
        var page = await SendAsync(port,
            prefix + code + version + "\r\n" + headers + "\r\n").WaitAsync(ct);
        Check.Require(page.EndsWith(SignInCallback.AcknowledgementPage(true),
            StringComparison.Ordinal) && await pending == code,
            "A valid callback with browser headers did not receive a complete receipt");
    }

    private static async Task MalformedRequestsAsync(int port)
    {
        var redirect = new Uri("http://127.0.0.1:" + port + "/oauth/dropbox/callback/");
        var path = redirect.AbsolutePath;

        var pending = ReturnAttemptAsync(redirect, "state-third");
        var invalidPage = await SendAsync(port, "BOGUS / HTTP/1.1\r\n\r\n");
        Check.Require(invalidPage.Contains(Text.Get(TextKey.SignInReturnInvalid),
            StringComparison.Ordinal),
            "An invalid request line did not serve the retry copy");
        await SendAsync(port, "GET " + path + "?code=abc&state=state-third HTTP/1.1\r\n\r\n");
        Check.Require(await Returned(pending) == "abc", "An invalid request line ended the attempt");

        pending = ReturnAttemptAsync(redirect, "state-fourth");
        var wrongStatePage = await SendAsync(port,
            "GET " + path + "?code=abc&state=wrong HTTP/1.1\r\nHost: localhost\r\n\r\n");
        Check.Require(wrongStatePage.Contains(Text.Get(TextKey.SignInReturnInvalid),
            StringComparison.Ordinal) &&
                      !wrongStatePage.Contains("abc", StringComparison.Ordinal)
                          && !pending.IsCompleted,
            "A malformed return did not serve the retry copy, reflected a callback value or settled the attempt");
        var otherPath = await SendAsync(port,
            "GET /other?code=abc&state=state-fourth HTTP/1.1\r\nHost: localhost\r\n\r\n");
        Check.Require(otherPath.EndsWith(SignInCallback.AcknowledgementPage(false),
            StringComparison.Ordinal) && !pending.IsCompleted,
            "A return on another path was accepted");
        var empty = await SendAsync(port, "GET " + path + "?state=state-fourth HTTP/1.1\r\n\r\n");
        Check.Require(empty.EndsWith(SignInCallback.AcknowledgementPage(false),
            StringComparison.Ordinal) && !pending.IsCompleted,
            "A verified return without a code settled the attempt");
        await SendAsync(port, "GET " + path + "?code=def&state=state-fourth HTTP/1.1\r\n\r\n");
        Check.Require(await Returned(pending) == "def",
            "A verified return after an unverified one did not complete");

        pending = ReturnAttemptAsync(redirect, "state-denied");
        var unverified = await SendAsync(port,
            "GET " + path + "?state=wrong&error=access_denied HTTP/1.1\r\n\r\n");
        Check.Require(unverified.EndsWith(SignInCallback.AcknowledgementPage(false),
            StringComparison.Ordinal) && !pending.IsCompleted,
            "An unverified return was reported as a provider denial or settled the attempt");
        var denied = await SendAsync(port,
            "GET " + path + "?state=state-denied&error=access_denied HTTP/1.1\r\n\r\n");
        try
        {
            await Returned(pending);
            throw new InvalidDataException("A denied return was accepted");
        }
        catch (InvalidOperationException error)
            when (error.Message == Text.Get(TextKey.SignInReturnRetry)) { }
        Check.Require(denied.Contains($"<h1>{Text.Get(TextKey.SignInDeniedHeading)}</h1>",
            StringComparison.Ordinal) &&
            denied.Contains(Text.Get(TextKey.SignInReturnDenied), StringComparison.Ordinal) &&
            !denied.Contains("access_denied", StringComparison.Ordinal)
                && !denied.Contains("state-denied", StringComparison.Ordinal),
            "A denied return served the wrong page or disclosed callback data");
    }

    private static Task Disconnect(
        Func<string, CancellationToken, Task<(
        string AccountId, string RootNamespaceId, string HomeNamespaceId)>> verify,
        CredentialStore store, string connection, CancellationToken ct) =>
            SignIn.PrepareDisconnect(verify, store, connection)(ct);

    private static async Task DisconnectOwnershipAsync(List<string> failures)
    {
        var vault = new CredentialStoreChecks.Vault();
        var store = vault.Store();
        const string accountOwner = "acct-owner-a";
        const string accountOther = "acct-owner-b";
        var connectionOwner = Connections.CreateConnectionId(accountOwner);
        var connectionOther = Connections.CreateConnectionId(accountOther);
        Func<string, CancellationToken, Task<(
            string AccountId, string RootNamespaceId, string HomeNamespaceId)>> verify =
            (token, _) =>
            {
                Check.Require(token == "legacy-fixture",
                    "Unexpected legacy token passed to verification");
                return Task.FromResult((accountOwner, "root-a", "home-a"));
            };
        try
        {
            foreach (var entry in new[] { "missing", "fixed", "own" })
            {
                if (entry == "fixed")
                    vault.Put(CredentialStore.RegisteredTarget, "legacy-fixture");
                if (entry == "own")
                    store.Save(connectionOther, "own-b");
                foreach (var refresh in new[] { false, true })
                {
                    var sends = 0;
                    Task<HttpResponseMessage> Refused(HttpRequestMessage _, CancellationToken __)
                    {
                        sends++;
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
                        {
                            Content = new StringContent("""{"error":"invalid_grant"}""")
                        });
                    }
                    var classified = false;
                    try
                    {
                        if (refresh)
                            await SignIn.AccessTokenSource(Wired(Refused), store, connectionOther,
                                accountOther, "root-b", "home-b").GetAccessTokenAsync(default);
                        else
                            await SignIn.VerifyAccountAsync(Refused, store, connectionOther,
                                default);
                    }
                    catch (InvalidDataException error)
                    {
                        classified = error.Message == Text.Get(TextKey.SignInReturnRetry);
                    }
                    catch (DropboxCredentialUnavailableException)
                    {
                        classified = refresh;
                    }
                    if (!classified || sends != (entry == "missing" ? 0 : 1))
                        failures.Add(entry + (refresh ? " refresh" : " first-bind")
                            + " credential lost the typed sign-in cause");
                }
            }
            await Disconnect(verify, store, connectionOther, default);
            Check.Require(store.ReadOwn(connectionOther) is null
                && store.ReadLegacy() == "legacy-fixture",
                "Disconnecting another account deleted the legacy owner's credential or kept its own");

            await Disconnect(verify, store, connectionOwner, default);
            Check.Require(store.ReadLegacy() is null,
                "The proven legacy credential survived its owner's disconnect");

            // A revoked legacy credential is unusable and removed.
            vault.Put(CredentialStore.RegisteredTarget, "legacy-fixture");
            await Disconnect((_, _) => throw new DropboxCredentialUnavailableException(
                connectionOwner),
                store, connectionOwner, default);
            Check.Require(store.ReadLegacy() is null, "A revoked legacy credential was kept");

            // Offline/unproven legacy ownership completes the local disconnect and leaves the fixed
            // entry. An HTTP timeout surfaces as a non-caller OperationCanceledException with
            // an inner TimeoutException.
            vault.Put(CredentialStore.RegisteredTarget, "legacy-fixture");
            foreach (var (error, cause) in new (Exception, string)[]
            {
                (new OperationCanceledException("timeout", new TimeoutException()),
                    "An HTTP timeout"),
                (new IOException(), "An interrupted response body"),
                (new HttpRequestException(), "An offline legacy owner"),
                (new InvalidDataException(), "An incomplete identity response")
            })
            {
                store.Save(connectionOwner, "own-a");
                var completed = false;
                try
                {
                    await Disconnect((_, _) => throw error, store, connectionOwner, default);
                    completed = true;
                }
                catch (Exception observed) when (ReferenceEquals(observed, error)) { }
                if (!completed || store.ReadOwn(connectionOwner) is not null
                    || store.ReadLegacy() != "legacy-fixture")
                    failures.Add(cause
                        + " aborted the local disconnect or removed the unproven fixed entry");
            }

            await MalformedDisconnectAsync(store, connectionOwner, failures,
            [
                (HttpStatusCode.OK, "[]", null),
                (HttpStatusCode.OK, """{"access_token":1}""", null),
                (HttpStatusCode.OK, """{"access_token":"fixture","expires_in":999999999999}""",
                    null),
                (HttpStatusCode.BadRequest, """{"error":"\uD800"}""", null)
            ]);

            store.Save(connectionOwner, "before-reconnect");
            var held = new TaskCompletionSource<(string, string, string)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var disconnect = Disconnect((_, _) => held.Task, store, connectionOwner, default);
            vault.Store().Save(connectionOwner, "after-reconnect");
            held.SetResult((accountOther, "root-b", "home-b"));
            await Check.Within("the delayed disconnect", ct => disconnect.WaitAsync(ct));
            Check.Require(store.ReadOwn(connectionOwner) == "after-reconnect",
                "Delayed disconnect removed the credential of a successfully reconnected account");

            store.Save(connectionOwner, "own-c");
            var cancelled = new CancellationToken(canceled: true);
            try
            {
                await Disconnect((_, ct) => throw new OperationCanceledException(ct), store,
                    connectionOwner, cancelled);
                throw new InvalidDataException("Disconnect swallowed cancellation");
            }
            catch (OperationCanceledException e) when (e.CancellationToken == cancelled) { }
            Check.Require(store.ReadOwn(connectionOwner) is null
                && store.ReadLegacy() == "legacy-fixture",
                "Cancellation changed disconnect custody");
        }
        finally
        {
            store.Remove(connectionOwner);
            store.Remove(connectionOther);
        }
    }

    private const string ValidTokenReply = """{"access_token":"fixture"}""";

    /// <summary>Verify both credential consumers with an unrelated fixed credential and the real
    /// account route.</summary>
    public static async Task UnrelatedCredentialAsync()
    {
        var vault = new CredentialStoreChecks.Vault();
        var store = vault.Store();
        const string accountOther = "acct-owner-b";
        var connectionOther = Connections.CreateConnectionId(accountOther);
        Check.Require(store.ReadOwn(connectionOther) is null,
            "The synthetic account fixture is occupied");
        try
        {
            vault.Put(CredentialStore.RegisteredTarget, "legacy-fixture");
            const string otherIdentity =
                """{"account_id":"acct-owner-a","root_info":{"root_namespace_id":"root-a","home_namespace_id":"home-a"}}""";
            foreach (var refresh in new[] { false, true })
            {
                var calls = 0;
                Task<HttpResponseMessage> Reply(HttpRequestMessage _, CancellationToken __) =>
                    Task.FromResult(
                    new HttpResponseMessage(HttpStatusCode.OK) { Content =
                        new StringContent(++calls == 1 ? ValidTokenReply : otherIdentity) });
                var classified = false;
                try
                {
                    if (refresh)
                        await SignIn.AccessTokenSource(Wired(Reply), store, connectionOther, accountOther,
                            "root-b", "home-b").GetAccessTokenAsync(default);
                    else
                        await SignIn.VerifyAccountAsync(Reply, store, connectionOther, default);
                }
                catch (InvalidDataException error)
                {
                    classified = error.Message == Text.Get(TextKey.SignInReturnRetry);
                }
                catch (DropboxCredentialUnavailableException)
                {
                    classified = refresh;
                }
                catch (InvalidOperationException) { }
                Check.Require(classified && calls == 2 && store.ReadLegacy() == "legacy-fixture",
                    "Unrelated legacy credential masked missing own credential: "
                        + (refresh ? "refresh" : "first bind"));
            }
        }
        finally
        {
            store.Remove(connectionOther);
        }
    }

    /// <summary>Verify local removal when a malformed response reaches the account route.</summary>
    public static async Task MalformedAccountDisconnectAsync()
    {
        var vault = new CredentialStoreChecks.Vault();
        var store = vault.Store();
        var connection = Connections.CreateConnectionId("acct-owner-a");
        Check.Require(store.ReadOwn(connection) is null,
            "The synthetic account fixture is occupied");
        var failures = new List<string>();
        try
        {
            vault.Put(CredentialStore.RegisteredTarget, "legacy-fixture");
            await MalformedDisconnectAsync(store, connection, failures,
            [
                (HttpStatusCode.OK, """{"access_token":"bad\r\nheader"}""", null),
                (HttpStatusCode.OK, ValidTokenReply,
                    """{"account_id":"\uD800","root_info":{"root_namespace_id":"r","home_namespace_id":"h"}}"""),
            ]);
            Check.Require(failures.Count == 0, string.Join("; ", failures));
        }
        finally
        {
            store.Remove(connection);
        }
    }

    private static async Task MalformedDisconnectAsync(CredentialStore store,
        string connectionOwner, List<string> failures,
        (HttpStatusCode Status, string Token, string? Account)[] replies)
    {
        foreach (var (status, tokenBody, accountBody) in replies)
        {
            store.Save(connectionOwner, "own-a");
            var completed = false;
            var calls = 0;
            try
            {
                await Disconnect((legacy, token) => SignIn.OpenIdentityAsync((_, _) =>
                    Task.FromResult(new HttpResponseMessage(status) { Content =
                        new StringContent(++calls == 1 ? tokenBody : accountBody!) }),
                    connectionOwner, legacy, token), store, connectionOwner, default);
                completed = true;
            }
            catch (Exception e) when (e is InvalidOperationException or FormatException) { }
            if (!completed || calls != (accountBody is null ? 1 : 2)
                || store.ReadOwn(connectionOwner) is not null
                || store.ReadLegacy() != "legacy-fixture")
                failures.Add(status == HttpStatusCode.BadRequest
                    ? "Malformed OAuth error Unicode aborted disconnect or changed unproven ownership" :
                    "Malformed provider reply aborted disconnect or changed unproven ownership");
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(1);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    internal static async Task<string> SendAsync(int port, string request) =>
        Encoding.UTF8.GetString(await SendBytesAsync(port, request));

    private static async Task<byte[]> SendBytesAsync(int port, string request)
    {
        using var response = new MemoryStream();
        await Check.Within("the reply on the callback port", async ct =>
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port, ct);
            await using var stream = client.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes(request), ct);
            await stream.CopyToAsync(response, ct);
        });
        return response.ToArray();
    }

    internal static Dictionary<string, string> Query(Uri uri) => Fields(uri.Query);

    private static string Base64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
