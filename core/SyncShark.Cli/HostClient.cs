using System.IO.Pipes;
using SyncShark.Cli.Shared;

namespace SyncShark.Cli;

/// <summary>Sends one command to the authenticated host. Never replays a request.</summary>
public sealed class HostClient
{
    private readonly string name;
    /// <summary>A client for the current user's host.</summary>
    public HostClient() : this(PipeName.Name) { }
    internal HostClient(string name) => this.name=name;

    /// <summary>Null exit means definite pre-send absence; ReceivedExit distinguishes a command failure from a broken exchange.</summary>
    public async Task<(int? ExitCode, bool ReceivedExit)> SendAsync(CliInvocation invocation, TextWriter output, TextWriter error, CancellationToken ct)
    {
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var (absent, connected) = await PeerIdentity.ConnectAsync(pipe, name, SettingsParser.Load().HostPipeConnectTimeoutMilliseconds, ct);
        if (absent) return (null, false);
        using var peer = connected ?? throw new UnauthorizedAccessException();
        var result = await new CliExchange(pipe, invocation, output, error, ct).Run();
        pipe.Dispose();
        if (invocation.CommandKey == CommandKeys.HostStop && result is (0, true)) await peer.WaitForExitAsync(ct);
        return result;
    }
}
