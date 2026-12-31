namespace SyncShark.Cases.Tests.Fakes;

/// <summary>How a scripted call fails. ReadBetweenRenames fails nothing: the feed asks for its next read between the two renames of a change of capitals. EditedOnTheWay neither: another device edits the item just before the write takes effect.</summary>
public enum FaultKind { RateLimited, NamespaceBusy, LostAfterWrite, LostBeforeWrite, Changed, CursorReset, ListingFailed, AccessDenied, TooManyFiles, ReadBetweenRenames, EditedOnTheWay }
/// <summary>One scripted failure: the call, its member and which occurrence of the call.</summary>
public sealed record Fault(string Call, int Member, int Occurrence, FaultKind Kind);
