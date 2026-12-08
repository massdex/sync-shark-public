using SyncShark.Core.Tests.Dropbox;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Dropbox;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

// An app builds a fresh attached host and its API in process from the portable constructors and the shared provider factory.
internal static class PortableCompositionChecks
{
    private sealed class NoSignIn : SignIn.IAuthorizer
    {
        public Task<(string AccessToken, string? RefreshToken, DateTime ExpiresUtc, string? AccountId, IReadOnlyList<string> Scopes)>
            AuthorizeAsync(DropboxApi api, CancellationToken ct) => throw new NotSupportedException();
    }

    public static async Task Run()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var credentials = new CredentialStoreChecks.Vault().Store();
            using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((_, _) => throw new InvalidOperationException("Building a provider must not call Dropbox")));
            var root = temp.FullName;
            var commands = new Commands(root, DropboxProviderChecks.BoundApi(http, TimeProvider.System), credentials, new NoSignIn());
            var host = new SyncShark.Host.Host(id => commands.ProviderFor(id, default), new PortableNames(), (_, _) => throw new NotSupportedException());
            _ = new HostApi(host, commands);
            var id = Connections.CreateConnectionId("fixture-account");
            try { host.Provider(id); throw new InvalidOperationException("An unconnected account got a provider"); }
            catch (DropboxCredentialUnavailableException) { }
            commands.Connections.SetConnected(root, ref root, id, true); credentials.Save(id, "fixture-refresh");
            commands.Verified[id] = ("fixture-account", "root", "home");
            var (reader, writer) = host.Provider(id);
            Check.Require(reader is DropboxProvider && ReferenceEquals(reader, writer) && ReferenceEquals(host.Provider(id).Reader, reader),
                "The shared factory did not give one Dropbox provider per connection");
            host.Attach(null, null, Path.Combine(temp.FullName, "store.db"), Path.Combine(temp.FullName, "logs"), () => { });
            await host.StopAsync(default);
        }
        finally { temp.Delete(true); }
    }
}
