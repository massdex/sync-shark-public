namespace Massdex.SyncShark.Engine.Run;

/// <summary>One pair's runner, queue, adapters and lifetime state inside the host.</summary>
internal sealed class HostMember(PairConfig pair)
{
    internal PairConfig Pair = pair;
    internal readonly PairRunner Runner = new();
    internal WorkQueue Queue = null!;
    internal PathScope Paths = null!;
    internal ISide Local = null!, Dropbox = null!;
    internal RunLog? Log;
    internal DriveType Type;
    internal VolumeTrim? Trim;
    internal JournalPosition? JournalWake;
    internal CancellationTokenSource? RepairFinished;
    internal int Closing;
    internal bool Admitted;
    internal CancellationTokenSource? Stop;
    internal volatile Task<bool> Boot=Task.FromResult(false);
    // Repair never waits for AutoSync's start-up catch-up: null while it is still running: the boot caller keeps the unfinished-job visit and Repair lists instead of replaying.
    internal bool? CaughtUp => Boot is {IsCompletedSuccessfully:true} boot ? boot.Result : null;
    internal Task Live = Task.CompletedTask, Manual = Task.CompletedTask;
    internal CancellationTokenSource? ManualStop, Opening;
    internal Task Setup=Task.CompletedTask, DebtWake=Task.CompletedTask;
    internal bool DebtChanged, DebtUnread=true; // DebtUnread: a StateReadFailed notice may be open (true until the first good read)
    internal int RepairFailures;
    // The member's one automatic Repair retry: the lifetime whose waiter serves RetryAt, and the latest provider deadline. Under lock(m).
    internal CancellationToken BackoffLifetime;
    internal long? RetryAt, FloorAt;
    // Open notices whose own automatic retry re-raised them (id -> the At it left): not retried again until that At changes, a full Repair or a new member. Under lock(m).
    internal readonly Dictionary<long,DateTimeOffset> Refused=[];
    internal readonly AsyncLocal<Action<RunEvent>?> OperationLog=new();
    internal void Event(RunEvent value) { if(OperationLog.Value is {} sink) sink(value); else Log?.Write(value); }
}
