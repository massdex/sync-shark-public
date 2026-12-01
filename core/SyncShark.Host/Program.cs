using SyncShark.Cli.Shared;
using SyncShark.Core.Store;
using SyncShark.Dropbox;

namespace SyncShark.Host;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var lifetime = new CancellationTokenSource();
        using var server = new HostServer();
        void Interrupt(object? _, ConsoleCancelEventArgs e) { e.Cancel = true; lifetime.Cancel(); }
        Console.CancelKeyPress += Interrupt;
        try {
            if (!await server.ClaimAsync(lifetime.Token)) { HostServer.Ready(args); return CliSyntax.SuccessExitCode; }
            string path = ResourceNames.DatabasePath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            Db? existing = null;
            string? refusal;
            try {
                refusal = await ImportStep.RunAsync(Path.GetDirectoryName(path)!, lifetime.Token);
                if (refusal == null && File.Exists(path)) existing = await Db.OpenAsync(path, lifetime.Token);
            } catch (Exception e) when (e is not (NotImplementedException or OperationCanceledException or OutOfMemoryException)) { refusal = e.Message; }
            var commands = new Commands();
            var host = new Host(pair => {
                var scope = AccountScope(commands, pair.ConnectionId, lifetime.Token);
                var provider = new DropboxProvider(scope, new Dispatcher(scope));
                return (provider, provider);
            });
            host.Attach(existing, refusal, path, ResourceNames.LogDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), lifetime.Cancel);
            var serving = server.ServeAsync((a, o, e, token) => commands.ExecuteAsync(a, host, o, e, token), host.StopAsync, lifetime.Token);
            try {
                HostServer.Ready(args);
                if (refusal != null) { await serving; return CliSyntax.TransientExitCode; }
                var starting = host.StartAsync(lifetime.Token);
                if (await Task.WhenAny(starting, serving) == serving) await lifetime.CancelAsync();
                await starting;
                await serving;
            } finally { await lifetime.CancelAsync(); await serving; }
            return CliSyntax.SuccessExitCode;
        } catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return CliSyntax.SuccessExitCode; }
        catch (Exception e) when (e is not (NotImplementedException or OutOfMemoryException)) {
            Console.Error.WriteLine(RunLog.FailureTag(e));
            return CliSyntax.TransientExitCode;
        } finally { Console.CancelKeyPress -= Interrupt; }
    }

    private static DropboxApi AccountScope(Commands commands, string connectionId, CancellationToken ct)
    {
        if (!commands.Connections.Read(commands.ProductRoot).Contains(connectionId, StringComparer.Ordinal))
            throw new InvalidDataException(Text.Get(TextKey.AccountMissing, (TextArg.Account, connectionId)));
        // The host's synchronous provider factory runs once per connection, not once per pair or request.
        var identity = commands.Verified.TryGetValue(connectionId, out var known) ? known :
            SignIn.VerifyAccountAsync(commands.Api.SendAsync, commands.Credentials, connectionId, ct).GetAwaiter().GetResult();
        var token = SignIn.AccessTokenSource(commands.Api.SendAsync, commands.Credentials, connectionId,
            identity.AccountId, identity.RootNamespaceId, identity.HomeNamespaceId);
        return commands.Api.CreateAccountScope(new Host.DiagnosticLog(), token, identity.RootNamespaceId);
    }
}
