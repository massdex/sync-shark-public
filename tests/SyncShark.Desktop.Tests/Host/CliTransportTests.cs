using System.Diagnostics;
using System.IO;
using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.Tests.Host;

public sealed class CliTransportTests
{
    [Fact]
    public async Task Child_receives_literal_argv_without_proxies_and_streams_before_exit()
    {
        var directory = Directory.CreateTempSubdirectory();
        var exe = Path.Combine(directory.FullName, "fake cli.exe");
        var source = Path.ChangeExtension(exe, ".cs");
        using var ready = new EventWaitHandle(false, EventResetMode.AutoReset);
        var gateName = Guid.NewGuid().ToString("N");
        using var gate = new EventWaitHandle(false, EventResetMode.ManualReset, gateName);
        var proxies = new[] { "hTtP_pRoXy", "Https_Proxy" }.ToDictionary(s => s, Environment.GetEnvironmentVariable);
        try
        {
            await File.WriteAllTextAsync(source, """
                using System;
                using System.Threading;
                class Fake {
                    static int Main(string[] args) {
                        foreach (var key in Environment.GetEnvironmentVariables().Keys) {
                            if (String.Equals((string)key, "HTTP_PROXY", StringComparison.OrdinalIgnoreCase) ||
                                String.Equals((string)key, "HTTPS_PROXY", StringComparison.OrdinalIgnoreCase)) return 1;
                        }
                        if (args.Length != 2) return 2;
                        Console.WriteLine(args[0]); Console.Out.Flush();
                        using (var gate = EventWaitHandle.OpenExisting(args[1])) if (!gate.WaitOne(30000)) return 3;
                        if (args[0] == "flood") { Console.Write(new string('x', 100000)); Console.Error.Write(new string('y', 100000)); }
                        Console.Write("tail"); Console.Error.Write("diagnostic"); return 17;
                    }
                }
                """);
            var compiler = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                @"Microsoft.NET\Framework\v4.0.30319\csc.exe");
            var compile = new ProcessStartInfo(compiler) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[] { "/nologo", "/out:" + exe, source }) compile.ArgumentList.Add(arg);
            using var build = Process.Start(compile)!;
            await build.WaitForExitAsync();
            Assert.Equal(0, build.ExitCode);
            foreach (var key in proxies.Keys) Environment.SetEnvironmentVariable(key, "fixture");
            const string target = "a space \"quoted\" & literal";
            var lines = new List<string>();
            var transport = new CliTransport(exe, "CLI not installed");
            var pending = transport.RunAsync([target, gateName], line => { lines.Add(line); if (line == target) ready.Set(); });
            try
            {
                Assert.True(await Task.Run(() => ready.WaitOne(TimeSpan.FromSeconds(20))));
                Assert.False(pending.IsCompleted);
            }
            finally { gate.Set(); await pending; }
            var reply = await pending;
            Assert.Equal(17, reply.ExitCode);
            Assert.Equal(target + Environment.NewLine + "tail", reply.Stdout);
            Assert.Equal("diagnostic", reply.Stderr);
            Assert.Equal(new[] { target, "tail" }, lines);
            var flood = await transport.RunAsync(["flood", gateName]);
            Assert.Equal(17, flood.ExitCode);
            Assert.EndsWith("tail", flood.Stdout);
            Assert.EndsWith("diagnostic", flood.Stderr);
            Assert.Contains("truncated", flood.Stdout);
            Assert.Contains("truncated", flood.Stderr);
            Assert.True(flood.Stdout.Length < 100000 && flood.Stderr.Length < 100000);
            gate.Reset();
            using var cancel = new CancellationTokenSource();
            var stopped = await transport.RunAsync([target, gateName], _ => cancel.Cancel(), cancel.Token);
            Assert.Equal(ReplyState.Lost, stopped.State);
            var missing = await new CliTransport(exe + ".absent", "CLI not installed").RunAsync([]);
            Assert.Equal(ReplyState.NotSent, missing.State);
            Assert.Equal("CLI not installed", missing.Stderr);
        }
        finally
        {
            foreach (var (key, value) in proxies) Environment.SetEnvironmentVariable(key, value);
            try { directory.Delete(true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* Best effort: unique OS-temp fixture. */ }
        }
    }
}
