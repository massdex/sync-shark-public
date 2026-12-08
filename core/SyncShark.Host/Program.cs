using SyncShark.Cli.Shared;
using SyncShark.Core.Store;

namespace SyncShark.Host;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var lifetime = new CancellationTokenSource();
        using var server = new HostServer();
        Host? activeHost = null;
        void Interrupt(object? _, ConsoleCancelEventArgs e) { e.Cancel = true; if (activeHost != null) activeHost.shutdownReason = RunHistory.Quit; lifetime.Cancel(); }
        Console.CancelKeyPress += Interrupt;
        try {
            if (!await server.ClaimAsync(lifetime.Token)) { HostServer.Ready(args); return CliSyntax.SuccessExitCode; }
            string path = ResourceNames.DatabasePath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            Db? existing = null;
            string? refusal = null;
            try {
                if (File.Exists(path)) existing = await Db.OpenAsync(path, lifetime.Token);
            } catch (Exception e) when (e is not (NotImplementedException or OperationCanceledException or OutOfMemoryException)) { refusal = e.Message; }
            var commands = new Commands();
            var host = new Host(account => commands.ProviderFor(account, lifetime.Token));
            activeHost = host;
            host.Attach(existing, refusal, path, ResourceNames.LogDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), lifetime.Cancel);
            var serving = server.ServeAsync(new HostApi(host,commands), host.StopAsync, lifetime.Token);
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
}
