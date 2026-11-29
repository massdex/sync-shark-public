namespace SyncShark.Core.Tests.Fakes;

public enum FaultKind { RateLimited, NamespaceBusy, LostAfterWrite, LostBeforeWrite, Changed, CursorReset, ListingFailed, AccessDenied, FileInUse, TooManyFiles }
public sealed record Fault(string Call, int Member, int Occurrence, FaultKind Kind);

/// <summary>Members are zero-based; occurrences count whole calls, starting at one.</summary>
public sealed class Faults
{
    private readonly Dictionary<(string, int, int), FaultKind> pending = [];
    private readonly Dictionary<string, int> counts = [];

    public void Add(Fault fault)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fault.Member);
        ArgumentOutOfRangeException.ThrowIfLessThan(fault.Occurrence, 1);
        lock (pending) pending.Add((fault.Call, fault.Member, fault.Occurrence), fault.Kind);
    }

    internal int Begin(string call)
    {
        lock (pending) return counts[call] = counts.GetValueOrDefault(call) + 1;
    }

    internal FaultKind? Take(string call, int member, int occurrence)
    {
        lock (pending) return pending.Remove((call, member, occurrence), out var kind) ? kind : null;
    }
}
