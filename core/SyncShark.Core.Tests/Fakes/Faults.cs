namespace SyncShark.Core.Tests.Fakes;

public enum FaultKind { RateLimited, NamespaceBusy, LostAfterWrite, LostBeforeWrite, Changed, CursorReset, ListingFailed, AccessDenied, FileInUse, TooManyFiles }
public sealed record Fault(string Call, int Member, int Occurrence, FaultKind Kind);
public sealed class Faults { public void Add(Fault fault) => throw new NotImplementedException(); }
