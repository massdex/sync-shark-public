using System.Net;
using System.Text.Json;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Tests.Dropbox;
using SyncShark.Dropbox;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class AccountFactsChecks
{
    private static async Task GoogleFacts()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var store = new CredentialStoreChecks.Vault().Store(); var root = f.Folder.FullName;
        var id = Connections.CreateGoogleId("first"); var other = Connections.CreateConnectionId(ResourceNames.NewId());
        var outcome = "ok"; int calls = 0;
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((request, _) => {
            calls++;
            if (outcome == "offline") throw new HttpRequestException();
            if (outcome == "revoked") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) {
                Content = new StringContent("""{"error":"invalid_grant"}""") });
            if (outcome == "race" && request.Method == HttpMethod.Post) store.SaveGoogle(id, HostContractChecks.GoogleBundle);
            return DropboxProviderChecks.Json(request.RequestUri!.AbsolutePath switch {
                "/token" => HostContractChecks.GoogleGrant,
                "/v1/userinfo" => outcome == "wrong" ? """{"sub":"other"}""" : """{"sub":"first"}""",
                "/drive/v3/about" => """{"user":{"displayName":"Current"},"storageQuota":{"usage":"0","limit":"100"}}""",
                _ => throw new InvalidOperationException() });
        }));
        var commands = HostContractChecks.GoogleCommands(f, store, http); var api = new HostApi(f.Host, commands);
        commands.Connections.SetConnected(root, ref root, other, true); store.Save(other, "fixture-other");
        var path = Path.Combine(root, "state", "dropbox-connection.jsonl"); var original = File.ReadAllBytes(path);
        commands.Connections.SetConnected(root, ref root, id, true, "Saved"); store.SaveGoogle(id, HostContractChecks.GoogleBundle);
        var before = store.ObserveGoogle(id);
        Task<ApiResult> Read() => api.Call("account.list", new AccountList(id));
        Check.Require(ApiExchange.Required<AccountInfo[]>(await Read()).Single() == new AccountInfo(id, "Current", 0, 100,
            Provider: Connections.GoogleService, Verified: true) && calls == 3, "Wrong account, quota or verification");
        foreach (var (failure, verified) in new (string, bool?)[] { ("revoked", false), ("offline", null), ("wrong", false) }) {
            outcome = failure;
            Check.Require(ApiExchange.Required<AccountInfo[]>(await Read()).Single() == new AccountInfo(id, "Saved", Provider: Connections.GoogleService,
                Verified: verified) && store.ObserveGoogle(id) == before, "A failed read changed the account or lost its cause");
        }
        outcome = "race"; Check.Require((await Read()).Status == ApiResult.Stale, "A stale account refresh was published");
        Check.Require(ApiExchange.Required<AccountId>(await api.Call("account.disconnect", new AccountId(id))).Id == id &&
            store.ObserveGoogle(id) == null && store.ReadOwn(other) == "fixture-other" && original.SequenceEqual(File.ReadAllBytes(path)),
            "Google detach changed Dropbox membership or access");
        commands.Connections.SetConnected(root, ref root, id, true);
        Check.Require(await api.Call("account.connect", new ConnectAccount(Connections.GoogleService, Account: id)) is
            { Status: ApiResult.Failed, Refusal: TextKey.GoogleConnectAgain }, "A missing bundle asked for another refresh");
        store.SaveGoogle(id, HostContractChecks.GoogleBundle); before = store.ObserveGoogle(id);
        Check.Require((await api.Call("account.disconnect", new AccountId(other))).IsOk() && commands.Connections.Read(root).Single() == id &&
            store.ReadOwn(other) == null && store.ObserveGoogle(id) == before, "Dropbox detach changed Google membership or access");
        var retained = new CredentialStore(_ => before, (_, _) => throw new InvalidOperationException(), _ => throw new IOException());
        var broken = new HostApi(f.Host, HostContractChecks.GoogleCommands(f, retained, http));
        Check.Require((await broken.Call("account.disconnect", new AccountId(id))).Status == ApiResult.Partial && commands.Connections.Read(root).Count == 0,
            "Cleanup failure hid the removal or retained membership");
    }

    public static async Task Run()
    {
        await GoogleFacts();
        await using var fixture = new HostContractChecks.Fixture();
        const string account = "fixture-account", name = "Pair A account";
        var id = Connections.CreateConnectionId(account);
        var credentials = new CredentialStoreChecks.Vault().Store();
        credentials.Save(id, "fixture-refresh");
        int identities = 0, quotas = 0;
        string tokenAccount = account, identityAccount = account;
        HttpStatusCode identityStatus = HttpStatusCode.OK;
        using var cancel = new CancellationTokenSource();
        bool cancelIdentity = false, revoked = false;
        string? plan = "basic", usage = """{"used":17,"allocation":{".tag":"individual","allocated":100}}""";
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((request, _) => {
            if (request.RequestUri == Routes.Endpoint("oauth2/token"))
                return revoked ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"error":"invalid_grant"}""") }) :
                    DropboxProviderChecks.Json(JsonSerializer.Serialize(new { access_token = "fixture-access", account_id = tokenAccount }));
            if (request.RequestUri == Routes.Endpoint(DropboxProtocol.GetCurrentAccount)) {
                DropboxProviderChecks.CheckAccountRequest(request, "fixture-access");
                Interlocked.Increment(ref identities);
                if (cancelIdentity) { cancel.Cancel(); cancel.Token.ThrowIfCancellationRequested(); }
                if (identityStatus != HttpStatusCode.OK) return Task.FromResult(new HttpResponseMessage(identityStatus));
                return DropboxProviderChecks.Json(JsonSerializer.Serialize(new { account_id = identityAccount,
                    account_type = plan == null ? null : new Dictionary<string,string> { [".tag"] = plan },
                    root_info = new { root_namespace_id = "root", home_namespace_id = "home" } }));
            }
            Check.Require(request.RequestUri == Routes.Endpoint("users/get_space_usage"), "Unexpected account facts route");
            Interlocked.Increment(ref quotas);
            return usage == null ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)) : DropboxProviderChecks.Json(usage);
        }));
        var root = fixture.Folder.FullName;
        var commands = new SyncShark.Host.Commands(root, DropboxProviderChecks.BoundApi(http, TimeProvider.System), credentials);
        commands.Connections.SetConnected(root, ref root, id, true, name);
        Check.Require(identities == 0 && quotas == 0, "Account facts requested before listing");
        async Task Expect(ulong? used, ulong? total, int identityCalls, int quotaCalls, bool? verified) {
            var rows = (AccountInfo[])(await commands.Accounts(default)).Value!;
            var row = rows.Single();
            Check.Require(row == new AccountInfo(id, name, used, total, plan, DropboxProtocol.ProviderId, verified), "Incorrect account identity, verification, quota or plan");
            var json = JsonSerializer.SerializeToElement(row, ApiWire.Json);
            Check.Require(json.TryGetProperty("verified", out var value) == verified.HasValue &&
                (!verified.HasValue || value.GetBoolean() == verified), "Incorrect verification on the wire");
            Check.Require(identities == identityCalls && quotas == quotaCalls, "Unexpected verification or quota requests");
        }
        var missing = (AccountInfo[])(await commands.Accounts(default, "not-connected")).Value!;
        Check.Require(missing.Length == 0 && identities == 0 && quotas == 0, "A card refresh queried a different account");
        await Expect(17, 100, 1, 1, true);
        plan = null; usage = """{"used":0,"allocation":{".tag":"individual","allocated":0}}""";
        await Expect(0, 0, 2, 2, true);
        plan = "basic"; usage = null;
        await Expect(null, null, 3, 3, true);
        plan = null; usage = "{}";
        await Expect(null, null, 4, 4, true);
        identityStatus = HttpStatusCode.ServiceUnavailable;
        await Expect(null, null, 5, 4, null);
        identityStatus = HttpStatusCode.Unauthorized;
        await Expect(null, null, 6, 4, false);
        identityStatus = HttpStatusCode.OK; tokenAccount = "other-account";
        await Expect(null, null, 7, 4, false);
        identityAccount = tokenAccount;
        await Expect(null, null, 8, 4, false);
        tokenAccount = "";
        await Expect(null, null, 9, 4, null);
        cancelIdentity = true;
        try { await commands.Accounts(cancel.Token); throw new InvalidOperationException("Caller cancellation returned account rows"); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        cancelIdentity = false; revoked = true;
        await Expect(null, null, 10, 4, false);
        credentials.Remove(id);
        await Expect(null, null, 10, 4, false);
    }
}
