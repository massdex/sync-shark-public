using SyncShark.Cli.Shared;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class StatusChecks
{
    public static async Task Run()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start(); await f.Call(0, "pause"); var p = await f.Add("A");
        var text = await f.Call(0, "status", "--pair", p.Id); Check.Require(text.Contains("no Repair yet") && text.Contains(p.Id) && text.Contains("open notices: 0"), "Fresh status");
        var now = DateTimeOffset.UnixEpoch;
        text = await Status.Line(p, now, f.Host.Store!.Pairs, default);
        Check.Require(text.Contains(now.ToString("O")), "Status did not show the current Repair time");
        var logs = Path.Combine(f.Folder.FullName, ResourceNames.LogsFolder);
        var files = new LogFiles();
        var log = files.Resolve(logs, p.Id, ResourceNames.NewId())!;
        using (var writer = files.Open(log, f.Host.Settings.LogBufferCharacters)) {
            writer.WriteLine(now.ToString("O") + LogLine.FieldSeparator + LogLine.Of(nameof(RunEventKind.Stage), nameof(TextKey.StageRepair), "", "local=1; remote=1", LogLine.EndedOutcome));
            writer.WriteLine(now.AddDays(1).ToString("O") + LogLine.FieldSeparator + LogLine.Of(nameof(RunEventKind.Stage), nameof(TextKey.StageRepair), "", "local=1; remote=0", LogLine.EndedOutcome));
        }
        var restarted = new SyncShark.Host.Host(_ => throw new InvalidOperationException());
        restarted.Attach(f.Host.Store, null, f.PathToStore, logs, () => {});
        using (File.Open(log, FileMode.Open, FileAccess.Read, FileShare.None))
            Check.Require(await restarted.LastRepairEnd(p.Id, default) == null, "Locked history was reported as readable");
        using var output = new StringWriter();
        Check.Require(await f.Commands.ExecuteAsync(["status", "--pair", p.Id], restarted, output, TextWriter.Null, default) == 0, "Restarted status failed");
        text = output.ToString();
        Check.Require(text.Contains(now.ToString("O")) && !text.Contains("no Repair yet"), "Status did not show last observed Repair end");
    }
}
