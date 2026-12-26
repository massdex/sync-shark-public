extern alias cli;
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
        return await CliAnswerChecks.Served(server => HostServer.DispatchAsync(server,api,CancellationToken.None), async client => {
            var result = await new CliExchange(client,invocation,output,error,ct).Run();
            ct.ThrowIfCancellationRequested(); return result.ExitCode!.Value;
        }, "the command ended: " + string.Join(' ',args));
    }
}
