extern alias cli;
using System.IO.Pipes;
using SyncShark.Host;
using cli::SyncShark.Cli;
using cli::SyncShark.Cli.Shared;

namespace SyncShark.Core.Tests.Host;

// Exercise both released edges without starting or authenticating an installed host.
internal static class FixtureCommand
{
    internal static async Task<int> Run(string[] args, HostApi api, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var invocation = CliSyntax.Parse(args, out var problem);
        if (invocation == null || !OptionKeys.AcceptsChoice(invocation)) {
            await error.WriteLineAsync(problem ?? CliSyntax.Help()); return CliSyntax.UsageExitCode;
        }
        var name = Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var client = new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var connecting = server.WaitForConnectionAsync(ct); await client.ConnectAsync(ct); await connecting;
        var serving = HostServer.DispatchAsync(server,api,CancellationToken.None);
        try {
            var result = await new CliExchange(client,invocation,output,error,ct).Run();
            ct.ThrowIfCancellationRequested(); return result.ExitCode!.Value;
        }
        finally {
            client.Dispose();
            try { await serving; } catch (IOException) { }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
