using System.IO;
using System.IO.Pipes;
using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.Tests.Host;

/// <summary>How the Desktop client reports reaching the host pipe: absent, present but busy, or served by an untrusted process.</summary>
public sealed class LiveHostTests
{
    /// <summary>Calling the host pipe reports absent, busy and untrusted hosts with their matching status.</summary>
    [Theory, InlineData(false, false, ApiResult.NotRunning), InlineData(true, true, ApiResult.Unavailable), InlineData(true, false, ApiResult.NotTrusted)]
    public async Task Reaching_the_host_pipe_reports_absent_busy_and_untrusted_hosts(bool served, bool busy, string status)
    {
        var name = Guid.NewGuid().ToString("N");
        using var server = served ? new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly) : null;
        var waiting = server?.WaitForConnectionAsync();
        using var other = new NamedPipeClientStream(".", name, PipeDirection.InOut);
        if (busy) { other.Connect(); await waiting!; }
        // This test process serves the pipe, so its server is never the signed host.
        using var live = new LiveHost(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), name);
        Assert.Equal(status, (await live.Call(HostMethods.HostGet, new Empty())).Status);
    }
}
