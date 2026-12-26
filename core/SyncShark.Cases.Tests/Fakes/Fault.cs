namespace SyncShark.Cases.Tests.Fakes;

/// <summary>How a scripted call fails.</summary>
public enum FaultKind { RateLimited, NamespaceBusy, LostAfterWrite, LostBeforeWrite, Changed, CursorReset, ListingFailed, AccessDenied, TooManyFiles }
/// <summary>One scripted failure: the call, its member and which occurrence of the call.</summary>
public sealed record Fault(string Call, int Member, int Occurrence, FaultKind Kind);
