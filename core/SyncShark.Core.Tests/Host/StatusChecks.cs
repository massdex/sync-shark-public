using SyncShark.Cli.Shared;
using SyncShark.Core.Loop;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class StatusChecks
{
    public static async Task Run()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start(); var p = await f.AddPaused("A");
        var text = await f.Call(0, "status", "--pair", p.Id); Check.Require(text.Contains("no Repair yet") && text.Contains(p.Id) && text.Contains("open notices: 0"), "Fresh status");
        var now = DateTimeOffset.UnixEpoch;
        var logs = Path.Combine(f.Folder.FullName, ResourceNames.LogsFolder);
        var files = new LogFiles();
        var log = files.Resolve(logs, p.Id, ResourceNames.NewId())!;
        using (var writer = files.Open(log, f.Host.Settings.LogBufferCharacters)) {
            writer.WriteLine(now.AddMinutes(-1).ToString("O") + LogLine.FieldSeparator + LogLine.Of(nameof(RunEventKind.Stage), nameof(TextKey.StageRepair), "", "", LogLine.InProgressOutcome));
            writer.WriteLine(now.ToString("O") + LogLine.FieldSeparator + LogLine.Of(nameof(RunEventKind.Stage), nameof(TextKey.StageRepair), "", "local=1; remote=1", LogLine.EndedOutcome));
            writer.WriteLine(now.AddDays(1).ToString("O") + LogLine.FieldSeparator + LogLine.Of(nameof(RunEventKind.Stage), nameof(TextKey.StageRepair), "", "local=1; remote=0", LogLine.EndedOutcome));
        }
        var history = await files.History(logs,p.Id,f.Host.Settings.LogReadBufferBytes,default);
        Check.Require(history.Latest?.StartTime == now.AddMinutes(-1) && history.Latest.EndTime == now, "History must preserve both Repair marker times");
        var restarted = new SyncShark.Host.Host(_ => throw new InvalidOperationException(), Convergence.PcUser.Device(), (root, store) => new SyncShark.Core.LocalFeed.VolumeFeed(root, store, new SyncShark.Host.Host.DiagnosticLog()));
        restarted.Attach(f.Host.Store, null, f.PathToStore, logs, () => {});
        using (File.Open(log, FileMode.Open, FileAccess.Read, FileShare.None))
            Check.Require((await restarted.RunReader.History(p.Id, default)).Success == null, "Locked history was reported as readable");
        await restarted.Pause(null,true,default); await restarted.StartAsync(default);
        using var output = new StringWriter();
        Check.Require(await FixtureCommand.Run(["status", "--pair", p.Id], new HostApi(restarted,f.Commands), output, TextWriter.Null, default) == 0, "Restarted status failed");
        text = output.ToString();
        Check.Require(text.Contains(now.ToString("O")) && !text.Contains("no Repair yet"), "Status did not show last observed Repair end");

        var notice = Render.Reason(new(p.Id,"item",nameof(TextKey.FailLocalNoSpace),null,1,0),p);
        Check.Require(notice.Contains("not enough disk space") && !notice.Contains("paused") && !notice.Contains("Repair"),
            "A historical disk-space notice must not claim that syncing is paused or needs Repair");
        var other = await f.AddPaused("B");
        f.Cloud.DuringDownload = () => throw new System.ComponentModel.Win32Exception(112);
        foreach (var pair in new[] {p, other}) f.Cloud.User.Create(pair.RemoteRoot + "/item", [1,2]);
        await f.Call(0,"resume");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (f.Host.Progress(p.Id)?.Phase != PairPhase.DiskFull || f.Host.Progress(other.Id)?.Phase != PairPhase.DiskFull)
        { stop.Token.ThrowIfCancellationRequested(); await Task.Yield(); }
        var lines = (await f.Call(0,"status")).Split(Environment.NewLine);
        Check.Require(lines.Count(line => line == Text.Get(TextKey.StatusDiskFull)) == 1, "Two full pairs must show one disk-full line");
    }
}
