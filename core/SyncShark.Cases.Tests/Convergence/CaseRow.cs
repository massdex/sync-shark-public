namespace SyncShark.Cases.Tests.Convergence;

/// <summary>How the pairs of a row lie on the PC: one pair, one inside the other, or two on the same folder.</summary>
public enum WorldKind { Single, Nested, IdenticalRoots }
/// <summary>Whether a pair ends in step or with a failure that stays.</summary>
public enum EndState { Converged, Failing }
/// <summary>How the app stops before a restart.</summary>
public enum RestartKind { Clean, CrashAfterMember, LoseCursor }
/// <summary>How an entry can be read.</summary>
public enum EntryAccess { Normal, Unreadable, ReparseLink, Placeholder }
/// <summary>The kinds of random rows <see cref="CaseGenerator"/> expands.</summary>
public enum RandomFamily { Conflicts, FirstSync, Moves, FolderDeletes, Exclusions, FaultsAndRestarts, Churn, OverlappingPairs, OnlineOnly }
/// <summary>What a user does to an item, or asks the app to do.</summary>
public enum StimulusKind
{
    CreateFile, CreateFolder, Edit, EditKeepingSizeAndTime, Move, RenameCase, Delete,
    ReplaceFileWithFolder, ReplaceFolderWithFile, HardLink, OpenInUse, CloseInUse,
    AddExclusion, RemoveExclusion, SetIgnores, Repair, SafeSave, CreateReparseLink, CreatePlaceholder, FreeSpace, KeepOnPc, OpenFile, Reset, RegistrationLoss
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
/// <summary>The PC tree and the pairs a row starts from.</summary>
public sealed record StartState(IReadOnlyList<TreeEntry> PcTree, IReadOnlyList<PairStart> Pairs);

/// <summary>One step of a row on a pair; Settle waits for the sync to finish after it.</summary>
public abstract record CaseStep(string Pair, bool Settle);
/// <summary>One user change on one side.</summary>
public sealed record Stimulus(string Pair, Side Side, StimulusKind Operation, string Path,
    string? Target = null, byte[]? Bytes = null, DateTimeOffset? Modified = null, bool Settle = false) : CaseStep(Pair, Settle);
/// <summary>Create an NTFS directory junction on the PC, not a symbolic link.</summary>
public sealed record CreateJunction(string Pair, string Path, string Target, bool Settle = false) : CaseStep(Pair, Settle);
/// <summary>Makes a later call fail; OnFire is a user change made when it does.</summary>
public sealed record InjectFault(string Pair, Fakes.Fault Fault, bool Settle = false, Stimulus? OnFire = null) : CaseStep(Pair, Settle);
/// <summary>A user change made while the next download runs.</summary>
public sealed record DuringDownload(Stimulus Edit) : CaseStep(Edit.Pair, false);
/// <summary>The process dies in the next download just after it recycled the PC file at Path and before it installed the new version; the next Restart kills it there.</summary>
public sealed record KillAfterRecycle(string Pair, string Path) : CaseStep(Pair, false);
/// <summary>The child is deleted in Dropbox just before the next move there takes effect.</summary>
public sealed record BeforeRemoteMove(string Pair, string Child) : CaseStep(Pair, false);
/// <summary>Stops and starts the app, at a fault's member when one is given.</summary>
public sealed record Restart(string Pair, RestartKind Kind, Fakes.Fault? AtMember = null, bool Settle = false,
    Stimulus? InterruptedRename = null, Stimulus? WhileClosed = null, bool Paused = false, bool Walk = false, bool OnePage = false,
    bool FeedBehind = false, bool RefusedName = false) : CaseStep(Pair, Settle);

/// <summary>One effect of a sync. As <see cref="ExpectedPair.Effects"/> it is a move or a rename.</summary>
public sealed record ExpectedEffect(Side Side, Op Operation, string Path, string? Target = null);
/// <summary>A notice that must stand at the end.</summary>
public sealed record ExpectedNotice(string? Path, TextKey Cause);
/// <summary>The end of one pair. Effects are all the moves and renames that the engine makes and logs as done in the row, compared in every row; an empty list means none.
/// A file that comes back from the bin is a local move from its place there. A move whose answer was lost is not logged and not listed.
/// With EveryEffect the list holds all effects, not only the moves and renames.</summary>
public sealed record ExpectedPair(string Pair, EndState State, IReadOnlyList<TreeEntry> PcTree,
    IReadOnlyList<TreeEntry> RemoteTree, IReadOnlyList<ExpectedEffect> Effects,
    IReadOnlyList<ExpectedNotice> Notices, IReadOnlyList<string> RepairOnly, TextKey? PairError = null,
    IReadOnlyList<string>? BasedWithoutNeedHash = null, bool EveryEffect = false);
/// <summary>Offsets are relative to the configured cutoff at trim time, not hard-coded retention days.</summary>
public sealed record BinEntry(TreeEntry Entry, TimeSpan CreationOffsetFromCutoff);
/// <summary>Trims the recovery bin and names the entries that must stay.</summary>
public sealed record TrimBin(string Pair, IReadOnlyList<BinEntry> Entries, IReadOnlyList<string> ExpectedSurvivors,
    bool Settle = false) : CaseStep(Pair, Settle);
/// <summary>Adds a pair while the row runs.</summary>
public sealed record AddPair(string Pair, PairStart Configuration, bool Settle = false) : CaseStep(Pair, Settle);
/// <summary>Removes a pair while the row runs.</summary>
public sealed record RemovePair(string Pair, bool Settle = false) : CaseStep(Pair, Settle);
/// <summary>A random family and the seeds it runs with; no seeds means the world's own.</summary>
public sealed record FamilyRun(RandomFamily Family, IReadOnlyList<int> Seeds);
/// <summary>ChildrenFirstTombstones: a Dropbox folder move records its children's departures before the folder's. ContinuationLatency: Dropbox waits this long before each continue page.</summary>
public sealed record CaseRow(string Id, WorldKind World, StartState Setup, IReadOnlyList<CaseStep> Steps,
    IReadOnlyList<ExpectedPair> Expected, bool RemovableVolumeOnly = false, FamilyRun? Random = null, int? TurnSize = null, bool CheckNotices = true,
    bool ChildrenFirstTombstones = false, TimeSpan ContinuationLatency = default);
