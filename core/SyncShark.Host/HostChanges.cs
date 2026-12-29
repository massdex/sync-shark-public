using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>Counts the host's changes and lets a client wait for the next one or for more of a pair's log.</summary>
internal sealed class HostChanges(Host host)
{
    private readonly object changes = new();
    private long generation, lastStatusChange;
    private TaskCompletionSource? wake;
    internal long Generation { get { lock(changes) return generation; } }
    internal void Changed(bool state = true) => Publish(state,state);
    internal void Publish(bool advance,bool status,string? account = null) {
        lock(changes) {
            if (advance) generation++;
            if (status) lastStatusChange=generation;
            wake?.TrySetResult();
            wake = null;
        }
        // The other devices are told of a change whenever this device's own window reads its pairs again; what one pair reports concerns only its account.
        if (status) host.Sender?.Compare(account);
    }
    internal async Task<Wake> Watch(Watch input,CancellationToken ct) {
        if (input.Generation < 0 || (input.Pair == null) != (input.Log == null) || input.Pair == null && (input.Position != null || input.FollowActivity == false) || input.Position < 0) throw new ArgumentException(nameof(input));
        while (true) {
            Task wait;
            long now,status;
            lock(changes) {
                now = generation;
                status = lastStatusChange;
                wait = (wake ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            }
            var log = input.Pair == null ? null : host.CurrentLog(input.Pair);
            // A recovering request (no position) needs the same close proof once its writer retires.
            if (input.Pair is {} pair && input.Log is {} id && log?.Id != id) {
                // Pause appends its final stage after removing the member, while it still owns Gate.
                await host.Gate.WaitAsync(ct);
                try {
                    log=host.CurrentLog(pair);
                    if (log?.Id!=id) {
                        var result=await host.RunReader.Lines(new(pair,id,ShowFiles:true,Older:new()),ct);
                        var page=result.Value as LinePage;
                        var last=page?.Items.FirstOrDefault()?.Event;
                        bool closed=result.IsOk() && last is {} evt && (evt.Kind==RunEventKind.Stage && evt.What==nameof(TextKey.StagePaused) ||
                            RunHistory.Read(evt) is { Kind:RunHistory.AutoSync, Outcome:not RunHistory.Running });
                        // A retired ID never writes again, so a failed proof is final. A recovering request already holds the unavailable
                        // answer; it gets an available reply with no position, the terminal fact its followers end on.
                        return new(now,closed ? page!.Position : null,closed || !input.Position.HasValue) { Closed=closed,Fault=closed ? null : result.IsOk() ? ApiResult.Unreadable : result.Status,LastStatusChange=status };
                    }
                } finally { host.Gate.Release(); }
            }
            var tail = log?.Id == input.Log ? log?.Snapshot : null;
            // The client keeps its consumed read cursor separately while the writer is unavailable.
            long? position = tail?.Available == true ? tail.Value.Position : null;
            if (position != input.Position || input.FollowActivity != false && now != input.Generation) {
                var reply = new Wake(now,position,position.HasValue) {LastStatusChange=status,Fault=tail is {Available:false}?ApiResult.Unreadable:null};
                if (input.FollowActivity != true || now == input.Generation || status > input.Generation) return reply;
                return reply with {LivePairs=host.LivePairs()};
            }
            await wait.WaitAsync(ct);
        }
    }
}
