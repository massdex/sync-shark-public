extern alias cli;
using System.IO.Pipes;
using cli::SyncShark.Cli;
using HostLaunch = cli::SyncShark.Cli.Shared.HostLaunch;

namespace SyncShark.Core.Tests.Host;

public static class HostClientChecks
{
    public static async Task Run()
    {
        var result = await new HostClient(Guid.NewGuid().ToString("N")).SendAsync(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["status"])!, TextWriter.Null, TextWriter.Null, default);
        Check.Require(result.ExitCode is null && !result.ReceivedExit, "An absent host did not return definite pre-send absence");
        foreach (string[] words in new string[][] { ["dropbox","routes"], ["dropbox","api","--account","a","--route","files/download"] }) {
            var invocation = cli::SyncShark.Cli.Shared.CliSyntax.Parse(words)!;
            Check.Require(await cli::SyncShark.Cli.Cli.ResolveSend(invocation,(null,false),TextWriter.Null,_=>throw new InvalidOperationException(),
                _=>throw new InvalidOperationException(),default) == cli::SyncShark.Cli.Shared.CliSyntax.HostAbsentExitCode,"Dropbox preview started a host");
        }
        foreach (var busy in new[] { true, false }) {
            var name = Guid.NewGuid().ToString("N");
            using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var waiting = server.WaitForConnectionAsync();
            using var other = new NamedPipeClientStream(".", name, PipeDirection.InOut);
            if (busy) await Check.Within("another client held the pipe", async ct => { await other.ConnectAsync(ct); await waiting.WaitAsync(ct); });
            Exception? refused = null;
            try { await new HostClient(name).SendAsync(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["status"])!, TextWriter.Null, TextWriter.Null, default); }
            catch (Exception e) { refused = e; }
            // This check process serves the pipe, so its server is never the signed host.
            Check.Require(busy ? refused is TimeoutException : refused is UnauthorizedAccessException, "A present host pipe was not refused as busy or untrusted");
        }

        foreach (string[] command in new string[][] { ["notices", "rename-all"], ["notices", "keep-dropbox-all"],
            ["retry-all"], ["ignore-all"], ["notices", "restore-all"] }) {
            var preview = cli::SyncShark.Cli.Shared.CliSyntax.Parse([..command, "--pair", "p"])!;
            var absent = await cli::SyncShark.Cli.Cli.ResolveSend(preview, (null, false), TextWriter.Null,
                _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), default);
            Check.Require(absent == cli::SyncShark.Cli.Shared.CliSyntax.HostAbsentExitCode, "A preview started the host");
        }

        var folder = LogLine.Effect("MoveRemote", "Reports.pdf", "", "Remote", null, isFolder: true);
        Check.Require(cli::SyncShark.Cli.Shared.RunEvent.Parse(folder) is { What: "MoveRemote", IsFolder: true, Size: null }, "Folder type was lost without a byte count");

        // A long-lived host must not keep the caller's pipe open after the CLI exits. This one lives until the check closes the pipe it reads.
        var life = Guid.NewGuid().ToString("N");
        using var alive = new NamedPipeServerStream(life, PipeDirection.Out);
        using var caller = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        var probe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        Check.Require(await HostLaunch.StartAsync(probe, $"/d /c \"echo 1&more < \\\\.\\pipe\\{life} >nul\"", default) == 0,
            "The probe's readiness line was not read");
        await HostWaits.Comes("the launched host opened its pipe", alive.WaitForConnectionAsync());
        Check.Require(await HostLaunch.StartAsync(probe, $"/d /c if /i \"%CD%\"==\"{Environment.SystemDirectory}\" echo 1", default) == 0,
            "The host did not start in its executable directory");
        Check.Require(await HostLaunch.StartAsync(probe, "/d /c exit 7", default) == 7, "Readiness EOF must retain the failing exit code");
        caller.DisposeLocalCopyOfClientHandle();
        var eof = Task.Run(() => caller.Read(new byte[1], 0, 1));
        Check.Require(await HostWaits.Comes("the caller's pipe closed while the launched host ran", eof) == 0,
            "The launched host inherited the caller's pipe");
    }
}
