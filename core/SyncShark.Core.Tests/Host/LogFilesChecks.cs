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

    private static async Task ExportSnapshot()
    {
        var dir = Directory.CreateTempSubdirectory();
        try {
            var root = dir.FullName; var logs = ResourceNames.LogDirectory(root);
            var path = Path.Combine(root,LogFiles.ExportName);
            using var app = LogFiles.OpenApp(root);
            Check.Require(!Directory.Exists(logs),"Opening an idle client created state");
            ((ILog)app).Result("request","answer","a\nb");
            var run = new LogFiles().Resolve(logs,ResourceNames.NewId(),ResourceNames.NewId())!;
            byte[] tail = [.. Encoding.UTF8.GetBytes("old error with /Parent/Child"), 0xc2];
            File.WriteAllBytes(run,tail); File.WriteAllText(Path.Combine(logs,"trace.log"),"private trace");
            File.WriteAllText(Path.Combine(logs,"settings.json"),"private settings");
            await LogFiles.ExportAsync(logs,path,3,default);
            var original = File.ReadAllBytes(path); var text = Encoding.UTF8.GetString(original);
            Check.Require(original.AsSpan().IndexOf(tail) >= 0 && text.Contains(Path.GetFileName(run)) && !text.Contains("private") &&
                text.Contains(LogLine.Of("Issue","request","a\nb","","answer")),"Export lost the torn tail, app line or retained detail, or included non-logs");
            try { await LogFiles.ExportAsync(logs,path,3,default); throw new InvalidDataException("Existing export replaced"); } catch(IOException) { }
            Check.Require(File.ReadAllBytes(path).SequenceEqual(original),"Collision changed the previous export");
            try { await LogFiles.ExportAsync(logs,path+"-cancel",3,new CancellationToken(true)); throw new InvalidDataException("Cancelled export succeeded"); } catch(OperationCanceledException) { }
            using var held = File.Open(run,FileMode.Open,FileAccess.Read,FileShare.None);
            try { await LogFiles.ExportAsync(logs,path+"-locked",3,default); throw new InvalidDataException("Unreadable source skipped"); } catch(IOException) { }
        } finally { dir.Delete(true); }
    }

    public static async Task Run()
    {
        await PruneLockedLog();
        await ExportSnapshot();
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
