using SyncShark.Cli.Shared;

namespace SyncShark.Host;

public static class Program
{
    // One function: the host's whole life in order; each step must be undone by the ends below when a later one fails.
    public static async Task<int> Main(string[] args)
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        using var app = (IDisposable)Host.OpenAppLog(root, SettingsParser.Load().LogBufferCharacters);
        using var lifetime = new CancellationTokenSource();
        using var server = new HostServer();
        Host? activeHost = null;
        async Task Stop() {
            try { if(activeHost!=null) await activeHost.Drives.EndDrives(); }
            finally { await lifetime.CancelAsync(); }
        }
        void RequestStop() { _=Stop(); }
        void Interrupt(object? _, ConsoleCancelEventArgs e) {
            e.Cancel = true;
            if (activeHost != null) activeHost.ShutdownReason = RunHistory.Quit;
            RequestStop();
        }
        Console.CancelKeyPress += Interrupt;
        try {
            if (!await server.ClaimAsync(lifetime.Token)) {
                HostServer.Ready(args);
                return CliSyntax.SuccessExitCode;
            }
            var commands = new Commands();
            var host = new Host(account => commands.ProviderFor(account, lifetime.Token));
            activeHost = host;
            await host.AttachAsync(root, RequestStop, lifetime.Token);
            var api = new HostApi(host,commands);
            host.Drives.AttachDrives(api);
            var serving = server.ServeAsync(api, host.StopAsync, lifetime.Token);
            try {
                HostServer.Ready(args);
                if (host.Refusal != null) {
                    await serving;
                    return CliSyntax.TransientExitCode;
                }
                var starting = host.StartAsync(lifetime.Token);
                if (await Task.WhenAny(starting, serving) == serving) await lifetime.CancelAsync();
                await starting;
                await serving;
            } finally {
                await Stop();
                await serving;
            }
            return CliSyntax.SuccessExitCode;
        } catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return CliSyntax.SuccessExitCode; }
        catch (Exception e) when (e is not OutOfMemoryException) {
            LogFiles.Result(nameof(Main), RunLog.FailureTag(e));
            Console.Error.WriteLine(RunLog.FailureTag(e));
            return CliSyntax.TransientExitCode;
        } finally { Console.CancelKeyPress -= Interrupt; }
    }
}
