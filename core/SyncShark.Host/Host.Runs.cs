using SyncShark.Core.Act;
using SyncShark.Core.Loop;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

public sealed partial class Host
{
    internal readonly HostChanges Changes;
    // Launch owns the log until scheduling: a running loop can use it even before the member is published.
    private async Task LaunchNow(PairDef pair,CancellationToken ct,bool requested,Action<RunLog,PairLoop>? onRunner=null)
    {
        if (stopped || pair.LastError == nameof(TextKey.FailDriveRestored)) return;
        if (members.TryGetValue(pair.Id, out var previous) && !previous.Running.IsCompleted) {
            onRunner?.Invoke(previous.Log,previous.Loop);
            return;
        }
        pair = await PrepareLaunch(pair, ct);
        if (pair.Rules.Paused) return;
        ct.ThrowIfCancellationRequested();
        if (previous != null) {
            members.TryRemove(pair.Id,out _);
            previous.Log.Dispose();
            previous.Stop.Dispose();
        }
        var run = ResourceNames.NewId();
        var path = files.Resolve(Logs, pair.Id, run) ?? throw new InvalidDataException(pair.Id);
        var log = new RunLog(files, path, Settings.LogBufferCharacters,run,Changes.Changed,pair.ConnectionId);
        PairLoop loop;
        try {
            loop = Entry(pair);
            log.Watch((line,_) => Sender?.Written(pair.ConnectionId,line),out _);
            log.StartSession(requested);
            onRunner?.Invoke(log,loop);
        } catch {
            log.Dispose();
            throw;
        }
        var stop = new CancellationTokenSource();
        var running = Task.Run(async () => {
            DiagnosticLog.PairLog.Value = log;
            try { await loop.RunAsync(stop.Token); }
            finally { log.FinishSession(); }
        });
        members[pair.Id] = new(log,stop,loop,running);
        Changes.Changed();
        _ = running.ContinueWith(task => {
            log.End();
            RunReader.Evict(pair.Id);
            Changes.Changed();
        },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
    }
    private async Task<PairDef> PrepareLaunch(PairDef pair, CancellationToken ct)
    {
#if WINDOWS
        try {
            var (volume, file, type) = local.RootIdentity(pair.LocalRoot);
            if (pair.LocalDriveType == null && type is {} drive && pair.Roots is {} roots && roots.VolumeSerial == volume && roots.LocalRootFileId == file) {
                try {
                    if (await Store!.Pairs.SeedDriveTypeAsync(pair.Id, roots, drive, ct)) pair = pair with { LocalDriveType = drive };
                } catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { new DiagnosticLog().Line(RunLog.FailureTag(e)); }
            }
        }
        catch (Exception e) when(LocalErrors.RootReadCause(e) != null) { return pair; } // The pair's loop reads the folder too and decides the notice.
#endif
        await Sweep(pair, ct);
        Bindings.RefreshIcon(pair); // Registered pairs stay visible in Explorer while paused.
        return pair;
    }

    private async Task Cancel(string id, string reason = RunHistory.Completed)
    {
        if (!members.TryRemove(id, out var member)) return;
        member.Log.StopReason = reason;
        try {
            await member.Stop.CancelAsync();
            await member.Running;
        }
        catch (OperationCanceledException) when (member.Stop.IsCancellationRequested) { }
        finally {
            RunReader.Evict(id);
            member.Log.Dispose();
            member.Stop.Dispose();
        }
    }
    private void ActionStage(PairDef pair, TextKey key, string? priorRun = null)
    {
        var line = LogLine.Of(nameof(RunEventKind.Stage), key.ToString(), "", "", LogLine.EndedOutcome);
        if (members.TryGetValue(pair.Id, out var member)) {
            member.Log.Line(line);
            return;
        }
        var run = priorRun ?? ResourceNames.NewId();
        using var log = new RunLog(files, files.Resolve(Logs, pair.Id, run)!, Settings.LogBufferCharacters, run, Changes.Changed, pair.ConnectionId);
        log.Line(line);
    }
    internal IEnumerable<(PairDef Pair,string Log,PairActivitySlot.WorkingFile[] Files)> WorkingFiles(ActivityRequest request) {
        foreach(var pair in topology)
            if(Presentation.ActivityReader.Selected(request,pair) && LiveMember(pair.Id) is {} member)
                yield return (pair,member.Log.Id,member.Loop.Files);
    }
    private static bool Live(Member m) => !m.Stop.IsCancellationRequested && !m.Running.IsCompleted;
    private Member? LiveMember(string id) => members.TryGetValue(id,out var m) && Live(m) ? m : null;
    // Walks the table itself: its Keys would copy every key under all of its locks for each activity message.
    internal Dictionary<string,PairLiveStatus> LivePairs() {
        var live = new Dictionary<string,PairLiveStatus>();
        foreach (var (id,m) in members)
            if (Live(m) && m.Loop.Status is {} state) live.Add(id,new(state.Phase.ToString(),state.ObservationAttached,m.Loop.Activity));
        return live;
    }
    internal (PairStatus? Status,RunLog? Log,PairActivityInfo? Activity) LivePair(string id) =>
        LiveMember(id) is {} m ? (m.Loop.Status,m.Log,m.Loop.Activity) : default;
    internal PairStatus? Progress(string id) => members.TryGetValue(id,out var m) && !m.Running.IsCompleted ? m.Loop.Status : null;
    internal PairLoop Active(PairDef pair) => members.TryGetValue(pair.Id,out var member) && !member.Running.IsCompleted ? member.Loop :
        throw new InvalidDataException(Render.Reason(pair));
    internal RunLog? CurrentLog(string id) => members.TryGetValue(id,out var m) && !m.Running.IsCompleted ? m.Log : null;

}
