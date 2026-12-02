namespace SyncShark.Core.Tests.Fakes;

public enum FaultKind { RateLimited, NamespaceBusy, LostAfterWrite, LostBeforeWrite, Changed, CursorReset, ListingFailed, AccessDenied, FileInUse, TooManyFiles }
public sealed record Fault(string Call, int Member, int Occurrence, FaultKind Kind);

/// <summary>Members are zero-based; occurrences count whole calls, starting at one after arming.</summary>
public sealed class Faults
{
    private readonly Dictionary<(string, int, int), Fault> pending = [];
    private readonly Dictionary<string, int> counts = [];

    public void Add(Fault fault)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fault.Member);
        ArgumentOutOfRangeException.ThrowIfLessThan(fault.Occurrence, 1);
        lock (pending) pending.Add((fault.Call, fault.Member, checked(counts.GetValueOrDefault(fault.Call) + fault.Occurrence)), fault);
    }

    internal int Begin(string call)
    {
        lock (pending) return counts[call] = counts.GetValueOrDefault(call) + 1;
    }

    internal int PendingCount { get { lock (pending) return pending.Count; } }

    internal Fault? TakeLimit(string call, int occurrence, int members)
    {
        lock (pending)
        {
            foreach (var (key, fault) in pending)
                if (key.Item1 == call && key.Item3 == occurrence && fault.Member < members && fault.Kind is FaultKind.RateLimited or FaultKind.NamespaceBusy)
                { pending.Remove(key); return fault; }
            return null;
        }
    }

    internal Fault? Take(string call, int member, int occurrence)
    {
        lock (pending) return pending.Remove((call, member, occurrence), out var fault) ? fault : null;
    }
}
