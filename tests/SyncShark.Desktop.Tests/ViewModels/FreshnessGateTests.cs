using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>
/// Rule 1: one freshness owner. The check and the apply run in one UI-dispatcher callback;
/// advancing the scope drops every older reply, including one whose background read already ended.
/// </summary>
public sealed class FreshnessGateTests
{
    [Fact]
    public async Task An_older_reply_is_dropped_when_the_scope_advances_before_apply()
    {
        var dispatcher = new QueueingDispatcher();
        var gate = new FreshnessGate(dispatcher);
        var generation = gate.Advance();
        var read = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var applied = false;
        var applyTask = gate.ApplyAsync(generation, _ => read.Task, _ => applied = true);

        read.SetResult(1);
        await WaitUntilAsync(() => dispatcher.Count == 1);
        gate.Advance();
        dispatcher.RunNext();

        Assert.False(await applyTask);
        Assert.False(applied);
    }

    [Fact]
    public async Task A_current_read_failure_is_shown_but_an_obsolete_one_is_dropped()
    {
        var gate = new FreshnessGate(new SynchronousDispatcher());
        var generation = gate.Advance();
        Exception? shown = null;
        var applied = await gate.ApplyAsync(generation,
            _ => Task.FromException<int>(new InvalidOperationException("read failed")),
            _ => { },
            onError: exception => shown = exception);

        Assert.True(applied);
        Assert.Equal("read failed", shown?.Message);

        var queued = new QueueingDispatcher();
        var queuedGate = new FreshnessGate(queued);
        var old = queuedGate.Advance();
        Exception? obsolete = null;
        var task = queuedGate.ApplyAsync(old,
            _ => Task.FromException<int>(new InvalidOperationException("obsolete")),
            _ => { },
            onError: exception => obsolete = exception);
        await WaitUntilAsync(() => queued.Count == 1);
        queuedGate.Advance();
        queued.RunNext();
        Assert.False(await task);
        Assert.Null(obsolete);
    }

    [Fact]
    public async Task The_apply_only_runs_inside_the_dispatcher_callback()
    {
        var dispatcher = new QueueingDispatcher();
        var gate = new FreshnessGate(dispatcher);
        var generation = gate.Advance();
        var applied = false;

        var applyTask = gate.ApplyAsync(generation, _ => Task.FromResult(7), _ => applied = true);
        await WaitUntilAsync(() => dispatcher.Count == 1);

        Assert.False(applied);
        dispatcher.RunNext();
        Assert.True(await applyTask);
        Assert.True(applied);
    }

    [Fact]
    public async Task The_accept_predicate_and_apply_see_the_same_dispatcher_state()
    {
        var dispatcher = new QueueingDispatcher();
        var gate = new FreshnessGate(dispatcher);
        var generation = gate.Advance();
        var accepted = false;
        var applied = false;

        var applyTask = gate.ApplyAsync(generation, _ => Task.FromResult(3),
            _ => applied = true, value => accepted = value == 3);
        await WaitUntilAsync(() => dispatcher.Count == 1);
        gate.Advance();
        dispatcher.RunNext();

        Assert.False(await applyTask);
        Assert.False(accepted);
        Assert.False(applied);
    }

    [Fact]
    public void The_latest_generation_applies_a_current_reply_once()
    {
        var gate = new FreshnessGate(new SynchronousDispatcher());
        var generation = gate.Advance();
        var applied = 0;

        Assert.True(gate.Apply(generation, 9, _ => applied++));
        Assert.False(gate.Apply(generation - 1, 9, _ => applied++));
        Assert.Equal(1, applied);
    }

    [Fact]
    public async Task Activity_read_finishes_only_after_its_terminal_message_is_applied()
    {
        var dispatcher=new QueueingDispatcher();
        var commands = new Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost([]);
        using var vm = new Massdex.SyncShark.Desktop.ViewModels.Runs.RunsViewModel(TestHost.CreateHost(), dispatcher, commands);
        var load = vm.ApplyPairsAsync(commands.Pairs, true);
        Assert.Equal(1,dispatcher.Count);
        Assert.False(load.IsCompleted);
        Assert.Equal(Massdex.SyncShark.Desktop.Text.DesktopText.Get("ActivityReading"),vm.RunsEmptyState);
        dispatcher.RunNext(); await load;
        Assert.Equal(Massdex.SyncShark.Desktop.Text.DesktopText.Get("ActivityNoMatch"),vm.RunsEmptyState);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var index = 0; index < 200; index++)
        {
            if (condition())
            {
                return;
            }

            await Task.Yield();
        }

        throw new TimeoutException("The expected dispatcher work did not arrive.");
    }

    private sealed class QueueingDispatcher : IUiDispatcher
    {
        private readonly Queue<Action> _queue = new();

        internal int Count => _queue.Count;

        public void Invoke(Action action)
        {
            _queue.Enqueue(action);
        }

        internal void RunNext()
        {
            _queue.Dequeue()();
        }
    }
}
