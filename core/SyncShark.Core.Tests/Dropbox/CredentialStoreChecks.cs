using System.Text;
using System.Text.Json;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Dropbox;

internal static class CredentialStoreChecks
{
    internal sealed class Vault
    {
        private readonly Dictionary<string, (string Value, long Stamp)> entries = new();
        private long stamp;
        internal CredentialStore Store() =>
            new(key => entries.TryGetValue(key, out var entry) ? entry : null,
            (key, bytes) => Put(key, Encoding.UTF8.GetString(bytes)), key => entries.Remove(key));
        internal void Put(string key, string value) => entries[key] = (value, ++stamp);
    }

    public static async Task Run()
    {
        ServiceIsolation();
        var vault = new Vault();
        var store = vault.Store();
        var first = Connections.CreateConnectionId("fixture-one");
        var second = Connections.CreateConnectionId("fixture-two");
        var digits = new string('a', 24);
        Check.Require(CredentialStore.AccountTarget("connection-"
            + digits) == "massdex/account-access/v1/dropbox/sync-shark-" + digits
            + "/production/refresh-token", "released credential target changed");
        foreach (string id in new[] { "", digits, "connection-" + digits[..^1],
            "connection-" + digits + "a", "connection-" + digits.ToUpperInvariant() })
            Throws<InvalidDataException>(() => store.ReadOwn(id));
        Throws<ArgumentException>(() => store.Save(first, " "));
        Throws<ArgumentOutOfRangeException>(() => store.Save(first, new string('x', 2561)));
        vault.Put(CredentialStore.RegisteredTarget, "legacy-fixture");
        store.Save(first, "first-fixture");
        store.Save(first, "updated-fixture");
        Check.Require(await Opened(store, first, "fixture-one") == "updated-fixture"
            && await Opened(store, second, "fixture-two") == "legacy-fixture"
            && store.ReadOwn(second) == null, "credential isolation or fallback");
        await SignIn.PrepareDisconnect((_, _) =>
            Task.FromResult(("fixture-two", "root", "home")), store, second)(default);
        Check.Require(store.ReadOwn(second) == null && store.ReadLegacy() == null
            && store.ReadOwn(first) == "updated-fixture", "removed unrelated credential");
    }

    private static void ServiceIsolation()
    {
        var vault = new Vault();
        var store = vault.Store();
        var digits = new string('a', 24);
        var google = Connections.GoogleService + "-" + digits;
        var dropbox = "connection-" + digits;
        vault.Put(CredentialStore.RegisteredTarget, "legacy");
        store.Save(dropbox, "first");
        Check.Require(store.ObserveGoogle(google) == null, "Google fell back to Dropbox");
        vault.Put("massdex/account-access/v1/google-drive/sync-shark-" + digits + "/production/refresh-token", "second");
        var observed = store.ObserveGoogle(google)!.Value;
        Check.Require(observed.Value == "second", "wrong Google target");
        store.SaveGoogle(google, observed.Value);
        store.RemoveGoogleObserved(google, observed);
        Check.Require(store.ObserveGoogle(google) is { } current && current.Stamp != observed.Stamp,
            "stale detach deleted a renewed entry");
        store.RemoveGoogleObserved(google, store.ObserveGoogle(google)!.Value);
        Check.Require(store.ObserveGoogle(google) == null && store.ReadOwn(dropbox) == "first" &&
            store.ReadLegacy() == "legacy", "Google detach crossed vaults");
        store.SaveGoogle(google, "third");
        store.Remove(dropbox);
        Check.Require(store.ObserveGoogle(google)?.Value == "third", "Dropbox detach crossed vaults");
        Throws<InvalidDataException>(() => store.ReadOwn(google));
        Throws<InvalidDataException>(() => store.SaveGoogle(dropbox, "other"));
        Throws<InvalidDataException>(() => store.ObserveGoogle(google[..^1]));
        Throws<InvalidDataException>(() => store.RemoveGoogleObserved(dropbox, observed));
        Throws<ArgumentOutOfRangeException>(() => store.SaveGoogle(google, new string('x', 2561)));
    }

    // The credential a sign-in of this connection presents.
    private static async Task<string?> Opened(CredentialStore store, string connection,
        string account)
    {
        string? presented = null;
        await SignIn.OpenAccessTokenSourceAsync(SignInChecks.Wired(async (request, ct) =>
        {
            if (request.RequestUri != Routes.Endpoint("oauth2/token"))
                return await DropboxProviderChecks.Json(JsonSerializer.Serialize(new
                {
                    account_id = account,
                    root_info = new { root_namespace_id = "root", home_namespace_id = "home" }
                }));
            presented = SignInChecks.Fields(await request.Content!.ReadAsStringAsync(ct))[
                "refresh_token"];
            return await DropboxProviderChecks.Json("""{"access_token":"fixture"}""");
        }), store, connection, _ => { }, default);
        return presented;
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new InvalidDataException("Accepted invalid credential input");
    }
}
