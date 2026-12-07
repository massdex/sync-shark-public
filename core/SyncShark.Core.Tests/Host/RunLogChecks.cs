using SyncShark.Cli.Shared;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class RunLogChecks
{
    public static async Task Run()
    {
        var directory = Directory.CreateTempSubdirectory();
        try {
            var path = Path.Combine(directory.FullName, "run.log");
            await File.WriteAllTextAsync(path, "existing\n");
            var initial = new FileInfo(path).Length;
            var files = new LogFiles();
            using var log = new RunLog(files, path, SettingsParser.Load().LogBufferCharacters);
            var fact = new RunEvent(RunEventKind.Stage, "sample", "résumé\t", "one\ntwo", "");
            long end = -1; RunEvent? observed = null;
            using var watch = log.Watch((item, offset) => { observed = item; end = offset; }, out long start);
            var line = LogLine.Of(fact.Kind.ToString(), fact.What, fact.Path, fact.Detail, fact.Outcome);
            log.Line(line);
            Check.Require(observed == fact && start == initial && end == new FileInfo(path).Length, "watch offsets must count appended UTF-8 bytes");
            int records = 0;
            await foreach (var row in files.ReadAsync(path, start, end, SettingsParser.Load().LogReadBufferBytes, default)) {
                var tab = row.Text?.IndexOf(LogLine.FieldSeparator) ?? -1;
                Check.Require(row.WellFormed && tab > 0 && RunEvent.Parse(row.Text![(tab+1)..]) == fact, "persisted event did not round trip");
                records++;
            }
            log.Line(LogLine.Of(nameof(RunEventKind.Stage),nameof(TextKey.StageRepair),"","",LogLine.InProgressOutcome));
            var full=log.Snapshot.Full!;
            DateTimeOffset? recorded=null;
            await foreach(var row in files.ReadAsync(path,full.Start,end,SettingsParser.Load().LogReadBufferBytes,default))
                if(RunEvent.TryParseStored(row.Text,out var at,out _)) recorded=at;
            Check.Require(recorded.HasValue && full.StartTime==recorded,"Live Repair must expose its recorded marker time");
            watch.Dispose(); observed = null; log.Line(line);
            Check.Require(records == 1 && observed == null, "unsubscribed watcher received another record");
        } finally { directory.Delete(true); }
    }
}
