extern alias cli;
using System.Text;
using cli::SyncShark.Cli.Shared;
using Client = cli::SyncShark.Cli.Cli;

namespace SyncShark.Core.Tests.Host;

internal static class LogFilesChecks
{
    // Resolve into the test directory; the reader and CLI are real, with no host or live store.
    private sealed class Fixture(string folder) : ILogFiles
    {
        private readonly LogFiles files = new();
        public string? Resolve(string unused, string pair, string run) => files.Resolve(folder, pair, run);
        public long Length(string path) {
            var end = files.Length(path);
            File.AppendAllText(path, "\nlate record\n");
            return end;
        }
        public IAsyncEnumerable<(string? Text, bool WellFormed)> ReadAsync(string path, long start, long end, int buffer, CancellationToken ct) =>
            files.ReadAsync(path, start, end, buffer, ct);
        public TextWriter Open(string path, int buffer) => throw new InvalidOperationException();
    }

    private static async Task PruneLockedLog()
    {
        await using var f = new HostContractChecks.Fixture();
        Directory.CreateDirectory(f.LogFolder);
        var logs = new LogFiles();
        var locked = logs.Resolve(f.LogFolder, "pair", "locked")!;
        var sibling = logs.Resolve(f.LogFolder, "pair", "sibling")!;
        foreach (var path in new[] { locked, sibling }) {
            File.WriteAllText(path, ""); File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch);
        }
        var lines = new List<string>();
        SyncShark.Host.Host.DiagnosticLog.PairLog.Value = new Loop.RepairChecks.Log(lines.Add);
        using (File.OpenRead(locked)) await f.Start();
        Check.Require(f.Host.StartupState == SyncShark.Cli.Shared.Api.HostInfo.Ready && File.Exists(locked) && !File.Exists(sibling) &&
            lines.Count == 1 && lines[0].StartsWith(nameof(IOException) + "; ", StringComparison.Ordinal) && !lines[0].Contains(locked),
            "A locked old log must report once without its path, allow sibling pruning and leave the host ready");
        await f.Restart();
        Check.Require(!File.Exists(locked) && lines.Count == 1, "The next start did not prune the released log cleanly");
    }

    public static async Task Run()
    {
        await PruneLockedLog();
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var files = new Fixture(dir.FullName);
            Check.Require(files.Resolve("", "../outside", "r") == null, "log traversal accepted");
            var path = files.Resolve("", "p", "r")!;
            const string old = "2000-01-01T01:02:03.0000000+00:00\tStage\told stage\t\tstored detail\t\n";
            const string effect = "2000-01-01T01:02:03.0000000+00:00\tEffect\tUploaded\tfile.txt\t\tDropbox\n";
            foreach (bool show in new[] { false, true })
            {
                await File.WriteAllTextAsync(path, old + effect + "partial" + LogLine.TearMarker + "\n" + "broken\n" + old + "unfinished", new UTF8Encoding(false));
                string[] args = ["logs", "--pair", "p", "--run", "r"];
                using var output = new StringWriter();
                var code = await Client.RunAsync(show ? [..args, "--show-files"] : args, files, output, TextWriter.Null, default);
                var text = output.ToString();
                Check.Require(File.ReadAllText(path).EndsWith("late record\n", StringComparison.Ordinal) &&
                    !text.Contains(Text.Get(TextKey.HumanMalformedRecord, (TextArg.Value, "7"))), "CLI did not use the log owner's fixed boundary");
                Check.Require(code == 0 && text.Contains("01:02:03") && text.Split("stored detail").Length == 3 &&
                    text.Contains("file.txt") == show && !text.Contains(Text.Get(TextKey.HumanMalformedRecord, (TextArg.Value, "3"))) &&
                    text.Contains(Text.Get(TextKey.HumanMalformedRecord, (TextArg.Value, "6"))),
                    "detached read must retain old records, skip bad records and respect file visibility");
            }
            int records = 0;
            await foreach (var (text, valid) in files.ReadAsync(path, 0, Encoding.UTF8.GetByteCount(old), 1, default))
            {
                Check.Require(valid && text == old.TrimEnd('\n'), "snapshot reader changed the first record");
                records++;
            }
            Check.Require(records == 1, "read past snapshot end");
        }
        finally { dir.Delete(recursive: true); }
    }
}
