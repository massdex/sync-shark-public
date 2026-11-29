namespace SyncShark.Core.Tests.Convergence;

public enum WorldKind { Single, Nested, IdenticalRoots }
public enum EndState { Converged, Failing, Stopped }
public enum RestartKind { Clean, CrashAfterMember, LoseCursor }
public enum EntryAccess { Normal, Unreadable, ReparseLink, Placeholder }
public enum RandomFamily { Conflicts, FirstSync, Moves, FolderDeletes, Exclusions, FaultsAndRestarts, Churn, OverlappingPairs }
public enum StimulusKind
{
    CreateFile, CreateFolder, Edit, EditKeepingSizeAndTime, Move, RenameCase, Delete,
    ReplaceFileWithFolder, ReplaceFolderWithFile, HardLink, OpenInUse, CloseInUse,
    AddExclusion, RemoveExclusion, SetIgnores, Repair, Retry, ReplaceRoot, RestoreRoot,
    AcceptRootsKeep, AcceptRootsFirstSync, SafeSave, CreateReparseLink, CreatePlaceholder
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
public sealed record InjectFault(string Pair, Fakes.Fault Fault, bool Settle = false, Stimulus? OnFire = null) : CaseStep(Pair, Settle);
public sealed record Restart(string Pair, RestartKind Kind, Fakes.Fault? AtMember = null, bool Settle = false) : CaseStep(Pair, Settle);

public sealed record ExpectedEffect(Side Side, Op Operation, string Path, string? Target = null);
public sealed record ExpectedNotice(string? Path, TextKey Cause);
/// <summary>Effects is an exact multiset: each listed effect occurs exactly its listed multiplicity, no other effect occurs, and order is not asserted.</summary>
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
/// <summary>Assert the held item's notice and no additional attempt since the hold checkpoint.</summary>
public sealed record ExpectHeld(string Pair, string Path, Op Attempt, TextKey Notice, bool Settle = false) : CaseStep(Pair, Settle);
public sealed record FamilyRun(RandomFamily Family, IReadOnlyList<int> Seeds);
public sealed record CaseRow(string Id, WorldKind World, StartState Setup, IReadOnlyList<CaseStep> Steps,
    IReadOnlyList<ExpectedPair> Expected, string? DroppedReason = null, bool RemovableVolumeOnly = false, FamilyRun? Random = null);

public sealed class World
{
    public World(WorldKind kind, int seed) => throw new NotImplementedException();
    public Task RunAsync(CaseRow row, CancellationToken ct) => throw new NotImplementedException();
}
