using System.Text;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Dropbox;

internal static class CredentialStoreChecks
{
    internal sealed class Vault
    {
        private readonly Dictionary<string, (string Value, long Stamp)> entries = new();
        private long stamp;
        internal CredentialStore Store() => new(key => entries.TryGetValue(key, out var entry) ? entry : null,
            (key, bytes) => Put(key, Encoding.UTF8.GetString(bytes)), key => entries.Remove(key));
        internal void Put(string key, string value) => entries[key] = (value, ++stamp);
    }

    public static Task Run()
    {
        var vault = new Vault(); var store = vault.Store();
        var first = Connections.CreateConnectionId("fixture-one"); var second = Connections.CreateConnectionId("fixture-two");
        var digits = new string('a', 24);
        Check.Require(CredentialStore.AccountTarget("connection-" + digits) == "massdex/account-access/v1/dropbox/sync-shark-" + digits + "/production/refresh-token", "released credential target changed");
        foreach (string id in new[] { "", digits, "connection-" + digits[..^1], "connection-" + digits + "a", "connection-" + digits.ToUpperInvariant() })
            Throws<InvalidDataException>(() => store.Read(id));
        Throws<ArgumentException>(() => store.Save(first, " "));
        Throws<ArgumentOutOfRangeException>(() => store.Save(first, new string('x', 2561)));
        vault.Put(CredentialStore.RegisteredTarget, "legacy-fixture");
        store.Save(first, "first-fixture"); store.Save(first, "updated-fixture");
        Check.Require(store.Read(first) == "updated-fixture" && store.Read(second) == "legacy-fixture" && store.ReadOwn(second) == null, "credential isolation or fallback");
        store.RemoveLegacy(); store.Remove(second);
        Check.Require(store.Read(second) == null && store.Read(first) == "updated-fixture", "removed unrelated credential");
        return Task.CompletedTask;
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new InvalidDataException("Accepted invalid credential input");
    }
}
