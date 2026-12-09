namespace SyncShark.Core.Tests.Convergence;

public enum WorldKind { Single, Nested, IdenticalRoots }
public enum EndState { Converged, Failing }
public enum RestartKind { Clean, CrashAfterMember, LoseCursor }
public enum EntryAccess { Normal, Unreadable, ReparseLink, Placeholder }
public enum RandomFamily { Conflicts, FirstSync, Moves, FolderDeletes, Exclusions, FaultsAndRestarts, Churn, OverlappingPairs, OnlineOnly }
public enum StimulusKind
{
    CreateFile, CreateFolder, Edit, EditKeepingSizeAndTime, Move, RenameCase, Delete,
    ReplaceFileWithFolder, ReplaceFolderWithFile, HardLink, OpenInUse, CloseInUse,
    AddExclusion, RemoveExclusion, SetIgnores, Repair, Retry, ReplaceRoot, RestoreRoot,
    AcceptRootsKeep, AcceptRootsFirstSync, SafeSave, CreateReparseLink, CreatePlaceholder, FreeSpace, KeepOnPc, OpenFile, Reset, RegistrationLoss
}

/// <summary>Path retains the actual spelling. Null bytes denote a directory; an empty array denotes an empty file.</summary>
public sealed record TreeEntry(string Path, byte[]? Bytes, DateTimeOffset? Modified = null,
    EntryAccess Access = EntryAccess.Normal, string? LinkTarget = null);
/// <summary>Without seeded base rows, run a setup settle. Explicitly seeded rows take their file IDs from the world's PC.
/// Clock null means unmeasured; otherwise its offset and uncertainty determine whether the deletion time proves order.</summary>
public sealed record PairStart(string Pair, IReadOnlyList<TreeEntry> RemoteTree,
    IReadOnlyDictionary<string, BaseFacts>? BaseRows, IReadOnlyDictionary<string, DeletionRecord> Deletions,
    FirstRunPolicy Policy = FirstRunPolicy.NewestWins, bool FirstSyncDone = false, PairRules? Rules = null,
    (TimeSpan Offset, TimeSpan Uncertainty)? Clock = null);
public sealed record StartState(IReadOnlyList<TreeEntry> PcTree, IReadOnlyList<PairStart> Pairs);

public abstract record CaseStep(string Pair, bool Settle);
public sealed record Stimulus(string Pair, Side Side, StimulusKind Operation, string Path,
    string? Target = null, byte[]? Bytes = null, DateTimeOffset? Modified = null, bool Settle = false) : CaseStep(Pair, Settle);
/// <summary>Create an NTFS directory junction on the PC, not a symbolic link.</summary>
public sealed record CreateJunction(string Pair, string Path, string Target, bool Settle = false) : CaseStep(Pair, Settle);
public sealed record InjectFault(string Pair, Fakes.Fault Fault, bool Settle = false, Stimulus? OnFire = null) : CaseStep(Pair, Settle);
public sealed record DuringDownload(Stimulus Edit) : CaseStep(Edit.Pair, false);
/// <summary>The process dies in the next download just after it recycled the PC file at Path and before it installed the new version; the next Restart kills it there.</summary>
public sealed record KillAfterRecycle(string Pair, string Path) : CaseStep(Pair, false);
public sealed record BeforeRemoteMove(string Pair, string Child) : CaseStep(Pair, false);
public sealed record Restart(string Pair, RestartKind Kind, Fakes.Fault? AtMember = null, bool Settle = false) : CaseStep(Pair, Settle);

public sealed record ExpectedEffect(Side Side, Op Operation, string Path, string? Target = null);
public sealed record ExpectedNotice(string? Path, TextKey Cause);
public sealed record ExpectedPair(string Pair, EndState State, IReadOnlyList<TreeEntry> PcTree,
    IReadOnlyList<TreeEntry> RemoteTree, IReadOnlyList<ExpectedEffect> Effects,
    IReadOnlyList<ExpectedNotice> Notices, IReadOnlyList<string> RepairOnly, TextKey? PairError = null,
    IReadOnlyList<string>? SameStamp = null, IReadOnlyList<string>? BasedWithoutNeedHash = null);
/// <summary>Offsets are relative to the configured cutoff at trim time, not hard-coded retention days.</summary>
public sealed record BinEntry(TreeEntry Entry, TimeSpan CreationOffsetFromCutoff);
public sealed record TrimBin(string Pair, IReadOnlyList<BinEntry> Entries, IReadOnlyList<string> ExpectedSurvivors,
    bool Settle = false) : CaseStep(Pair, Settle);
public sealed record AddPair(string Pair, PairStart Configuration, bool Settle = false) : CaseStep(Pair, Settle);
public sealed record RemovePair(string Pair, bool Settle = false) : CaseStep(Pair, Settle);
public sealed record FamilyRun(RandomFamily Family, IReadOnlyList<int> Seeds);
/// <summary>ChildrenFirstTombstones: a Dropbox folder move records its children's departures before the folder's. ContinuationLatency: Dropbox waits this long before each continue page.</summary>
public sealed record CaseRow(string Id, WorldKind World, StartState Setup, IReadOnlyList<CaseStep> Steps,
    IReadOnlyList<ExpectedPair> Expected, string? DroppedReason = null, bool RemovableVolumeOnly = false, FamilyRun? Random = null, int? TurnSize = null, bool CheckNotices = true,
    bool ChildrenFirstTombstones = false, TimeSpan ContinuationLatency = default);
