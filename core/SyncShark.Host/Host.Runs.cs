using SyncShark.Core.Act;
using SyncShark.Core.Loop;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

public sealed partial class Host
{
    private readonly object changes = new();
    private long generation, lastStatusChange;
    private TaskCompletionSource? wake;
    internal long Generation { get { lock(changes) return generation; } }
    internal void Changed(bool state = true) => Publish(state,state);
    private void Publish(bool advance,bool status) {
        lock(changes) { if (advance) generation++; if (status) lastStatusChange=generation; wake?.TrySetResult(); wake = null; }
    }
    private async Task LaunchNow(PairDef pair,CancellationToken ct,bool repair=false,bool requested=false,Action<RunLog,PairLoop>? onRunner=null)
    {
        if (stopped || pair.LastError == nameof(TextKey.FailDriveRestored)) return;
        if (members.TryGetValue(pair.Id, out var previous) && !previous.Running.IsCompleted) {
            onRunner?.Invoke(previous.Log,previous.Loop);
            return;
        }
        bool accessible=true;
#if WINDOWS
        try {
            var (volume, file, type) = local.RootIdentity(pair.LocalRoot);
            if (pair.LocalDriveType == null && type is {} drive && pair.Roots is {} roots && roots.VolumeSerial == volume && roots.LocalRootFileId == file) {
                try {
                    if (await Store!.Pairs.SeedDriveTypeAsync(pair.Id, roots, drive, ct)) pair = pair with { LocalDriveType = drive };
                } catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { new DiagnosticLog().Line(RunLog.FailureTag(e)); }
            }
        }
        catch (Exception e) when(LocalErrors.RootReadCause(e) is {} reason) {
            accessible=false; await Store!.Pairs.SetPairErrorAsync(pair.Id,reason.ToString(),ct);
        }
#endif
        if(accessible) { await Sweep(pair, ct); RefreshIcon(pair); } // Registered pairs stay visible in Explorer while paused.
        if (pair.Rules.Paused) return;
        ct.ThrowIfCancellationRequested();
        if (previous != null) {
            members.TryRemove(pair.Id,out _); previous.Log.Dispose(); previous.Stop.Dispose();
        }
        var run = ResourceNames.NewId();
        var path = files.Resolve(logs, pair.Id, run) ?? throw new InvalidDataException(pair.Id);
        var log = new RunLog(files, path, Settings.LogBufferCharacters,run,Changed);
        var stop = new CancellationTokenSource();
        var loop = Entry(pair, log);
        if (repair) loop.RequestRepair();
        log.StartSession(requested);
        onRunner?.Invoke(log,loop);
        var running = Task.Run(async () => { DiagnosticLog.PairLog.Value = log; try { await loop.RunAsync(stop.Token); } finally { log.FinishSession(); } });
        members[pair.Id] = new(log,stop,loop,running);
        Changed();
        _ = running.ContinueWith(task => { log.End(); reader.Evict(pair.Id); Changed(); },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
    }
    private async Task Cancel(string id, string reason = RunHistory.Completed)
    {
        if (!members.TryRemove(id, out var member)) return;
        member.Log.StopReason = reason;
        try { await member.Stop.CancelAsync(); await member.Running; }
        catch (OperationCanceledException) when (member.Stop.IsCancellationRequested) { }
        finally {
            reader.Evict(id);
            member.Log.Dispose(); member.Stop.Dispose();
        }
    }
    private void ActionStage(string id, TextKey key, string? priorRun = null)
    {
        var line = LogLine.Of(nameof(RunEventKind.Stage), key.ToString(), "", "", LogLine.EndedOutcome);
        if (members.TryGetValue(id, out var member)) { member.Log.Line(line); return; }
        var run = priorRun ?? ResourceNames.NewId();
        using var log = new RunLog(files, files.Resolve(logs, id, run)!, Settings.LogBufferCharacters, run, Changed);
        log.Line(line);
    }
    internal (PairStatus? Status,RunLog? Log,PairActivityInfo? Activity) LivePair(string id) =>
        members.TryGetValue(id,out var m) && !m.Stop.IsCancellationRequested && !m.Running.IsCompleted ? (m.Loop.Status,m.Log,m.Loop.Activity) : default;
    internal PairStatus? Progress(string id) => members.TryGetValue(id,out var m) && !m.Running.IsCompleted ? m.Loop.Status : null;
    internal Task<(SyncShark.Cli.Shared.Api.RepairSpan? Latest,DateTimeOffset? Success,bool Complete)> History(string id,CancellationToken ct) => reader.History(id,ct);
    internal IAsyncEnumerable<(string,RunInfo)> Runs(RunList input,CancellationToken ct) => reader.Runs(input,ct);
    internal Task<ApiResult> Lines(RunLines input,CancellationToken ct) => reader.Lines(input,ct);
    internal PairLoop Active(PairDef pair) => members.TryGetValue(pair.Id,out var member) && !member.Running.IsCompleted ? member.Loop :
        throw new InvalidDataException(pair.LastError ?? Text.Get(TextKey.PairNotSyncing,(TextArg.Pair,pair.Id)));
    internal RunLog? CurrentLog(string id) => members.TryGetValue(id,out var m) && !m.Running.IsCompleted ? m.Log : null;
    internal async Task<Wake> Watch(Watch input,CancellationToken ct) {
        if (input.Generation < 0 || (input.Pair == null) != (input.Log == null) || input.Pair == null && (input.Position != null || input.FollowActivity == false) || input.Position < 0) throw new ArgumentException(nameof(input));
        while (true) {
            Task wait; long now,status;
            lock(changes) { now = generation; status = lastStatusChange; wait = (wake ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task; }
            var log = input.Pair == null ? null : CurrentLog(input.Pair);
            // A recovering request (no position) needs the same close proof once its writer retires.
            if (input.Pair is {} pair && input.Log is {} id && log?.Id != id) {
                // Pause appends its final stage after removing the member, while it still owns Gate.
                await Gate.WaitAsync(ct);
                try {
                    log=CurrentLog(pair);
                    if (log?.Id!=id) {
                        var result=await Lines(new(pair,id,ShowFiles:true,Older:new()),ct);
                        var page=result.Value as LinePage;
                        var last=page?.Items.FirstOrDefault()?.Event;
                        bool closed=result.IsOk() && last is {} evt && (evt.Kind==RunEventKind.Stage && evt.What==nameof(TextKey.StagePaused) ||
                            RunHistory.Read(evt) is { Kind:RunHistory.AutoSync, Outcome:not RunHistory.Running });
                        // A retired ID never writes again, so a failed proof is final. A recovering request already holds the unavailable
                        // answer; it gets an available reply with no position, the terminal fact its followers end on.
                        return new(now,closed ? page!.Position : null,closed || !input.Position.HasValue) { Closed=closed,Fault=closed ? null : result.IsOk() ? ApiResult.Unreadable : result.Status,LastStatusChange=status };
                    }
                } finally { Gate.Release(); }
            }
            var tail = log?.Id == input.Log ? log?.Snapshot : null;
            // The client keeps its consumed read cursor separately while the writer is unavailable.
            long? position = tail?.Available == true ? tail.Value.Position : null;
            if (position != input.Position || input.FollowActivity != false && now != input.Generation) {
                var reply = new Wake(now,position,position.HasValue) {LastStatusChange=status,Fault=tail is {Available:false}?ApiResult.Unreadable:null};
                if (input.FollowActivity != true || now == input.Generation || status > input.Generation) return reply;
                var live = new Dictionary<string,PairLiveStatus>();
                foreach (var member in members) {
                    var (state,_,activity)=LivePair(member.Key);
                    if (state!=null) live.Add(member.Key,new(state.Phase.ToString(),state.ObservationAttached,activity));
                }
                return reply with {LivePairs=live};
            }
            await wait.WaitAsync(ct);
        }
    }
}
