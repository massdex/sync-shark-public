using SyncShark.Core.Loop;

namespace SyncShark.Core.Tests.Host;

/// <summary>The waits of the Host checks: each ends on the event or state it names, and fails by that name under <see cref="Check.HangLimit"/> when it never comes.</summary>
internal static class HostWaits
{
    /// <summary>Waits for a task. When <paramref name="from"/>, the work that brings it, ends first, that work's own failure is reported at once.</summary>
    internal static async Task<T> Comes<T>(string awaited, Task<T> expected, Task? from = null)
    {
        await Comes(awaited, (Task)expected, from);
        return await expected;
    }

    /// <inheritdoc cref="Comes{T}"/>
    internal static Task Comes(string awaited, Task expected, Task? from = null) => Check.Within(awaited, async ct =>
    {
        if (from != null && await Task.WhenAny(expected, from).WaitAsync(ct) == from && !expected.IsCompleted)
        {
            await from;
            throw new InvalidDataException("Ended without it: " + awaited);
        }
        await expected.WaitAsync(ct);
    });

    /// <summary>Waits for a host state, looking again after each change the host announces.</summary>
    internal static Task Until(SyncShark.Host.Host host, string awaited, Func<bool> reached) => Check.Within(awaited, async ct =>
    {
        while (true)
        {
            var generation = host.Changes.Generation;
            if (reached()) return;
            await host.Changes.Watch(new(generation), ct);
        }
    });

    /// <summary>Waits for a fact nobody announces, such as a store row or a finished copy.</summary>
    internal static Task Until(string awaited, Func<bool> reached) => Check.Within(awaited, async ct =>
    {
        while (!reached())
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    });

    /// <summary>Waits until a running pair is idle; a pair that stops instead fails at once.</summary>
    internal static Task Idle(SyncShark.Host.Host host, string id) =>
        Until(host, $"pair {id} was idle", () => Running(host, id).Phase == PairPhase.Idle);

    /// <summary>The status of a pair that has to be running.</summary>
    internal static PairStatus Running(SyncShark.Host.Host host, string id) =>
        host.Progress(id) ?? throw new InvalidDataException($"Pair {id} is not running: {host.Store?.Pairs.Find(id)?.LastError ?? "no problem saved"}");

    /// <summary>Waits for a signal that a pair's own loop gives; a pair that stops without it fails at once.</summary>
    internal static async Task<T> FromPair<T>(SyncShark.Host.Host host, string id, string awaited, Task<T> expected)
    {
        await Until(awaited, () =>
        {
            var stopped = host.Progress(id) == null; // Read first: a pair may give the signal and then stop.
            if (stopped && !expected.IsCompleted) Running(host, id);
            return expected.IsCompleted;
        });
        return await expected;
    }
}
