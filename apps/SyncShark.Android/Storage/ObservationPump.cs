#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Handler = Android.OS.Handler;
using Looper = Android.OS.Looper;

namespace SyncShark.Android.Storage;

/// <summary>Waits on one attached pair's native queue on a thread of its own and has each batch recorded there.</summary>
/// <param name="member">The attached pair; its Stop token ends the pump.</param>
/// <param name="gate">The observer's lock that guards <paramref name="member"/>.</param>
/// <param name="record">Records what is pending; called with the pair's writer held.</param>
/// <param name="lose">Reports a failure that ends the observation.</param>
internal sealed class ObservationPump(PairObservation member, object gate, Func<CancellationToken, Task> record, Action<Exception> lose)
{
    internal Task Start() => Task.Factory.StartNew(PollThread, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

    private Task PollThread()
    {
        try
        {
            Looper.Prepare();
            using var looper = Looper.MyLooper()!;
            using var handler = new Handler(looper);
            SynchronizationContext.SetSynchronizationContext(new PollContext(handler));
            var pump = Pump(looper);
            Looper.Loop();
            return pump;
        }
        catch (Exception e) when (!member.Stop.IsCancellationRequested)
        {
            lose(e);
            return Task.CompletedTask;
        }
    }

    private async Task Pump(Looper looper)
    {
        var ct = member.Stop.Token;
        try
        {
            using var stop = ct.Register(member.Queue.Wake);
            var fds = member.Queue.PollDescriptors();
            while (!ct.IsCancellationRequested)
            {
                bool pending;
                lock (gate) { if (member.Lost) return; pending = member.CanRecord && member.Pending.Count != 0; }
                if (!pending)
                {
                    member.Trace?.Line("Poll", "", "watcher", "Idle");
                    member.Queue.Wait(fds);
                }
                // Resume on this attachment's looper before entering the next native wait.
                await member.Writer.WaitAsync(ct);
                try { ct.ThrowIfCancellationRequested(); await record(ct); }
                finally { member.Writer.Release(); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) when (!ct.IsCancellationRequested) { lose(e); }
        finally { looper.Quit(); }
    }
}
