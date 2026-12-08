extern alias cli;
using System.IO.Pipes;
using cli::SyncShark.Cli;

namespace SyncShark.Core.Tests.Host;

public static class HostClientChecks
{
    public static async Task Run()
    {
        var result = await new HostClient(Guid.NewGuid().ToString("N")).SendAsync(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["status"])!, TextWriter.Null, TextWriter.Null, default);
        Check.Require(result.ExitCode is null && !result.ReceivedExit, "An absent host did not return definite pre-send absence");

        // A long-lived host must not keep the caller's pipe open after the CLI exits.
        using var caller = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        var probe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        Check.Require(await HostClient.StartAsync(probe, "/d /c \"echo 1&ping -n 30 127.0.0.1 >nul\"", default) == 0,
            "The probe's readiness line was not read");
        Check.Require(await HostClient.StartAsync(probe, $"/d /c if /i \"%CD%\"==\"{Environment.SystemDirectory}\" echo 1", default) == 0,
            "The host did not start in its executable directory");
        Check.Require(await HostClient.StartAsync(probe, "/d /c exit 7", default) == 7, "Readiness EOF must retain the failing exit code");
        caller.DisposeLocalCopyOfClientHandle();
        var eof = Task.Run(() => caller.Read(new byte[1], 0, 1));
        Check.Require(await Task.WhenAny(eof, Task.Delay(TimeSpan.FromSeconds(10))) == eof && await eof == 0,
            "The launched host inherited the caller's pipe");
    }
}
