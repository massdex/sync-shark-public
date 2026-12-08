using System.Net;
using System.Text.Json;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Tests.Dropbox;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Host;

internal static class AccountFactsChecks
{
    public static async Task Run()
    {
        await using var fixture = new HostContractChecks.Fixture();
        const string account = "fixture-account", name = "Pair A account";
        var id = Connections.CreateConnectionId(account);
        var credentials = new CredentialStoreChecks.Vault().Store();
        credentials.Save(id, "fixture-refresh");
        int identities = 0, quotas = 0;
        string? plan = "basic", usage = """{"used":17,"allocation":{".tag":"individual","allocated":100}}""";
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((request, _) => {
            if (request.RequestUri == Routes.Endpoint("oauth2/token"))
                return DropboxProviderChecks.Json(JsonSerializer.Serialize(new { access_token = "fixture-access", account_id = account }));
            if (request.RequestUri == Routes.Endpoint(DropboxProtocol.GetCurrentAccount)) {
                Interlocked.Increment(ref identities);
                return DropboxProviderChecks.Json(JsonSerializer.Serialize(new { account_id = account,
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
        async Task Expect(ulong? used, ulong? total, int lists) {
            var rows = (AccountInfo[])(await commands.Accounts(default)).Value!;
            Check.Require(rows.Single() == new AccountInfo(id, name, used, total, plan, DropboxProtocol.ProviderId), "Incorrect account identity, quota or plan");
            Check.Require(identities == lists && quotas == lists, "Expected one request per facts route per list");
        }
        var missing = (AccountInfo[])(await commands.Accounts(default, "not-connected")).Value!;
        Check.Require(missing.Length == 0 && identities == 0 && quotas == 0, "A card refresh queried a different account");
        await Expect(17, 100, 1);
        plan = null; usage = """{"used":0,"allocation":{".tag":"individual","allocated":0}}""";
        await Expect(0, 0, 2);
        plan = "basic"; usage = null;
        await Expect(null, null, 3);
        plan = null; usage = "{}";
        await Expect(null, null, 4);
    }
}
