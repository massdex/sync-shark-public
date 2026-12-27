using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Core.Tests.Host;

internal static class ActionStageChecks
{
    public static async Task ResumeAfterRootRefusal()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var pair = await ConnectedPair(f, "First"); var other = await ConnectedPair(f, "Other");
        f.Cloud.User.Delete(pair.RemoteRoot); f.Cloud.User.CreateFolder(pair.RemoteRoot);
        await f.Call(0, "resume", "--pair", pair.Id);
        await HostWaits.Until(f.Host, "the pair stopped after its Dropbox folder was replaced", () => f.Host.CurrentLog(pair.Id) == null);
        Check.Require(f.Host.Store!.Pairs.Find(pair.Id)!.LastError == nameof(TextKey.FailRootChanged), "Expected a stopped runner after remote root replacement");
        var files = new LogFiles(); var runs = files.Retained(f.LogFolder, pair.Id).Count();
        await f.Call(0, "resume", "--pair", pair.Id); await f.Call(0, "resume");
        Check.Require(files.Retained(f.LogFolder, pair.Id).Count() == runs && f.Host.CurrentLog(other.Id) != null,
            "Resume started another run for the refused root or skipped the user-paused pair");
    }

    public static async Task ResumeAllAfterDisconnect()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var first = await ConnectedPair(f, "First"); var other = await ConnectedPair(f, "Other");
        await f.Call(0, "resume", "--pair", first.Id);
        Check.Require(f.Host.CurrentLog(first.Id) != null, "Pair never started before disconnect");
        await f.Call(0, "accounts", "disconnect", "--account", first.ConnectionId);
        Check.Require(f.Host.CurrentLog(first.Id) == null && !f.Host.Store!.Pairs.Find(first.Id)!.Rules.Paused, "Disconnect did not leave the resumed pair stopped");
        await f.Call(0, "resume");
        Check.Require(f.Host.CurrentLog(first.Id) == null && f.Host.CurrentLog(other.Id) != null, "Resume all restarted the disconnected pair or skipped the connected pair");
    }

    /// <summary>A pair that nobody paused is not running: its run ended by an error, or its account was disconnected. Taking an ignore rule away then
    /// saves the scan that finds what the rule hid, and adding one saves none.</summary>
    public static async Task IgnoreRemovedWhileStopped()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        foreach (var disconnected in new[] { false, true })
        {
            var pair = await ConnectedPair(f, disconnected ? "Disconnected" : "Failed");
            Task Ignores(string rules) => f.Call(0, "ignores", "set", "--pair", pair.Id, "--rules", rules);
            await Ignores("FileName:hidden.txt");
            if (!disconnected) { f.Cloud.User.Delete(pair.RemoteRoot); f.Cloud.User.CreateFolder(pair.RemoteRoot); }
            await f.Call(0, "resume", "--pair", pair.Id);
            if (disconnected) await f.Call(0, "accounts", "disconnect", "--account", pair.ConnectionId);
            await HostWaits.Until(f.Host, "the pair stopped", () => f.Host.CurrentLog(pair.Id) == null);
            var pairs = f.Host.Store!.Pairs;
            Check.Require(!pairs.Find(pair.Id)!.Rules.Paused, "Setup: the pair is paused, not stopped");
            await Ignores("FileName:hidden.txt;FileName:other.txt");
            var before = pairs.RepairOwed(pair.Id);
            await Ignores("FileName:other.txt");
            Check.Require(before == null && pairs.RepairOwed(pair.Id) is { Requested: true, UserOnly: false } && f.Host.CurrentLog(pair.Id) == null,
                $"Disconnected {disconnected}: owed after adding a rule {before}, after taking one away {pairs.RepairOwed(pair.Id)}");
        }
    }

    private static Task<PairDef> ConnectedPair(HostContractChecks.Fixture f, string name)
    {
        var root = f.Folder.FullName;
        if (f.Commands.ProductRoot != root) f.Commands = new(root, f.Commands.Api, new(_ => null, (_,_) => { }, _ => { }));
        var id = SyncShark.Dropbox.Connections.CreateConnectionId(name);
        f.Commands.Connections.SetConnected(root, ref root, id, true);
        return f.AddPaused(name, id);
    }

    public static async Task FinishCommittedResume()
    {
        await using var f = new HostContractChecks.Fixture(); using var stop = new CancellationTokenSource();
        var db = await SyncShark.Core.Store.Db.OpenAsync(f.PathToStore, f.Host.LocalFiles, default, new Loop.RepairChecks.Log(_ => stop.Cancel()));
        f.Host.Attach(db, null, f.PathToStore, f.LogFolder, () => { }); await f.Host.StartAsync(default);
        var pair = await f.AddPaused("Pair A");
        using (File.OpenRead(Path.Combine(f.Folder.FullName, ResourceNames.SettingsFile)))
        {
            try { await f.Host.Pause(pair, false, stop.Token); throw new InvalidOperationException("Denied replacement succeeded"); }
            catch (ItemFailedException e) when (e.Cause == TextKey.SettingsSaveFailed) { }
        }
        Check.Require(stop.IsCancellationRequested && db.Pairs.Find(pair.Id)!.Rules.Paused && f.Host.CurrentLog(pair.Id) == null,
            "A failed Resume started the runner");
        await f.Host.Pause(pair, false, default);
        Check.Require(!db.Pairs.Find(pair.Id)!.Rules.Paused && f.Host.CurrentLog(pair.Id) != null, "Explicit Resume did not launch");
    }

    public static async Task NotifyCommittedResume()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var pair = await f.AddPaused("Pair A"); var generation = f.Host.Changes.Generation;
        // The invalid log path fails runner admission after persistence, before any runner can notify clients; the pair is switched off again.
        f.Host.Attach(f.Host.Store, null, f.PathToStore, "\0", () => { });
        await f.Host.Pause(pair, false, default);
        Check.Require(f.Host.Store!.Pairs.Find(pair.Id) is { Rules.Paused: true, LastError: nameof(TextKey.PairNotSyncing) } && f.Host.CurrentLog(pair.Id) == null && f.Host.Changes.Generation > generation,
            "Clients were not notified of the committed Resume after launch failed");
    }

    public static async Task Run()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var pair = await f.Add("A");
        try { await f.Host.Pause(null, true, new CancellationToken(true)); throw new InvalidDataException("Cancelled pause succeeded"); }
        catch (OperationCanceledException) { }
        await f.Call(0, "pause"); await f.Call(0, "pause");
        await f.Call(0, "resume"); await f.Call(0, "resume");
        var stages = new List<string>(); int logs = 0;
        await foreach (var (_,run) in f.Host.RunReader.Runs(new(pair.Id), default)) {
            long position = 0; logs++;
            do {
                var result = await f.Host.RunReader.Lines(new(pair.Id, run.Log, position), default);
                Check.Require(result.Status == ApiResult.Ok, "Action history could not be read");
                var page = (LinePage)result.Value!;
                Check.Require(position != 0 || page.Items[0].Event is { What: LogLine.LogAccount } named && named.Detail == pair.ConnectionId, "A log does not start with its account");
                stages.AddRange(page.Items.Where(x => x.Event.Kind == RunEventKind.Stage).Select(x => x.Event.What));
                if (page.Next == null) break;
                position = page.Next.Value;
            } while (true);
        }
        Check.Require(stages.Count(s => s == LogLine.LogAccount) == logs, $"{logs} logs, accounts: {stages.Count(s => s == LogLine.LogAccount)}");
        foreach (var key in new[] { TextKey.StagePairAdded, TextKey.StagePaused, TextKey.StageResumed })
            Check.Require(stages.Count(s => s == key.ToString()) == 1, $"Expected one action in history: {key}");
        // A pair added while paused never runs, so the action itself makes the log and must name the account.
        var idle = await f.AddPaused("B");
        var rows = File.ReadAllLines(new LogFiles().Retained(f.LogFolder, idle.Id).Single().File.FullName);
        var added = rows.Select(row => RunEvent.TryParseStored(row, out _, out var item) ? item : default).ToArray();
        Check.Require(added is [{ What: LogLine.LogAccount } owner, { What: nameof(TextKey.StagePairAdded) }] && owner.Detail == idle.ConnectionId,
            "The log of a pair added while paused holds: " + string.Join(" | ", rows));
    }
}
