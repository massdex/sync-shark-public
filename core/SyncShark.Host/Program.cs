using SyncShark.Cli.Shared;

namespace SyncShark.Host;

public static class Program
{
    /// <summary>Builds the Windows API with the providers available for folder pairs.</summary>
    internal static HostApi CreateApi(Host host, Commands commands)
    {
        host.Providers.DrivesFor = id => commands.Google.Pairs(commands, host, id);
        return new HostApi(host, commands);
    }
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
            var host = new Host(account => commands.ProviderFor(account, lifetime.Token)) { SystemDeviceName = System.Net.Dns.GetHostName() }; // MachineName is cut and in capitals.
            activeHost = host;
            host.Sender = new(host, new(commands.ProductRoot), () =>
                commands.Connections.Read(commands.ProductRoot).Where(id => !Dropbox.Connections.IsGoogle(id)).ToArray());
            await host.AttachAsync(root, RequestStop, lifetime.Token);
            var api = CreateApi(host, commands);
            host.Drives.AttachDrives(api);
            var serving = server.ServeAsync(api, host.StopAsync, lifetime.Token);
            try {
                HostServer.Ready(args);
                var starting = host.StartAsync(lifetime.Token);
                if (await Task.WhenAny(starting, serving) == serving) await lifetime.CancelAsync();
                await starting;
                await serving;
            } finally {
                await Stop();
                await serving;
            }
            return host.Refusal == null ? CliSyntax.SuccessExitCode : CliSyntax.TransientExitCode;
        } catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return CliSyntax.SuccessExitCode; }
        catch (Exception e) when (e is not OutOfMemoryException) {
            LogFiles.Result(nameof(Main), RunLog.FailureTag(e));
            Console.Error.WriteLine(RunLog.FailureTag(e));
            return CliSyntax.TransientExitCode;
        } finally { Console.CancelKeyPress -= Interrupt; }
    }
}
