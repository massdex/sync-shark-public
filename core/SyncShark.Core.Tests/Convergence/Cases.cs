using static SyncShark.Core.Contracts.Op;
using static SyncShark.Core.Contracts.Side;
using static SyncShark.Core.Contracts.TextKey;
using static SyncShark.Core.Tests.Convergence.StimulusKind;

namespace SyncShark.Core.Tests.Convergence;

public static class Cases
{
    public static IEnumerable<CaseRow> Rows => Conflicts().Concat(FirstSync()).Concat(Moves()).Concat(Families());

    private static IEnumerable<CaseRow> Families()
    {
        foreach (var family in new[] { RandomFamily.Conflicts, RandomFamily.FirstSync, RandomFamily.Moves })
        {
            var a = Start([], []).Pairs[0];
            ExpectedPair end = new(A, EndState.Converged, [], [], [], [], []);
            yield return new(family.ToString(), WorldKind.Nested, new([], [a, a with { Pair = "B" }]), [],
                [end, end with { Pair = "B" }], Random: new(family, []));
        }
    }

    private const string A = "A", Item = "item", Old = "old", New = "new";
    private static readonly DateTimeOffset Early = DateTimeOffset.UnixEpoch.AddDays(1), Late = Early.AddSeconds(1);
    private static TreeEntry File(string path, params byte[] bytes) => new(path, bytes, Early);
    private static TreeEntry Dir(string path) => new(path, null, Early);
    private static Stimulus Change(Side side, StimulusKind op, string path, string? to = null) => new(A, side, op, path, to);
    private static Stimulus Put(Side side, StimulusKind op, TreeEntry item) => new(A, side, op, item.Path, Bytes: item.Bytes, Modified: item.Modified);
    private static ExpectedEffect Effect(Side side, Op op, string path, string? target = null) => new(side, op, path, target);
    private static ExpectedNotice Note(TextKey key, string path = Item) => new(path, key);
    private static readonly Stimulus SettleBase = new(A, Local, Repair, "", Settle: true);

    private static StartState Start(TreeEntry[] pc, TreeEntry[] remote, FirstRunPolicy policy = FirstRunPolicy.NewestWins,
        Dictionary<string, DeletionRecord>? deletions = null, PairRules? rules = null) => new(pc,
        [new(A, remote, null, deletions ?? [], policy, Rules: rules, Clock: (TimeSpan.Zero, TimeSpan.Zero))]);

    private static CaseRow Row(string id, StartState start, CaseStep[] steps, TreeEntry[] pc, ExpectedEffect[] effects,
        ExpectedNotice[]? notices = null, TreeEntry[]? remote = null, string[]? repairOnly = null,
        EndState state = EndState.Converged, string[]? sameStamp = null, string[]? basedUnread = null) => new(id, WorldKind.Single, start, steps,
        [new(A, state, pc, remote ?? pc, effects, notices ?? [], repairOnly ?? [], SameStamp: sameStamp, BasedWithoutNeedHash: basedUnread)]);

    // Settle identical trees first: real file IDs, revs and hashes become the baseline without a transfer.
    private static CaseRow FromBase(string id, TreeEntry[] baseline, CaseStep[] steps, TreeEntry[] pc,
        ExpectedEffect[] effects, ExpectedNotice[]? notices = null, TreeEntry[]? remote = null,
        string[]? repairOnly = null, PairRules? rules = null, string[]? sameStamp = null) => Row(id, Start(baseline, baseline, rules: rules),
        steps, pc, effects, notices, remote, repairOnly, sameStamp: sameStamp);

    private static IEnumerable<CaseRow> Conflicts()
    {
        TreeEntry before = File(Item, 1) with { Modified = Early.AddSeconds(-1) }, pc = File(Item, 2), db = File(Item, 3), newer = db with { Modified = Late };
        TreeEntry folder = Dir(Item), child = File("item/child", 4);
        ExpectedEffect up = Effect(Remote, Upload, Item), down = Effect(Local, Download, Item);
        CaseStep[] tie = [Put(Local, Edit, pc), Put(Remote, Edit, db)];
        yield return FromBase("A03EqualTrustedTimes", [before], tie, [pc], [up], [Note(InfoTiePcWon)]);
        yield return FromBase("A03UnequalTrustedTimes", [], [Put(Local, CreateFile, pc), Put(Remote, CreateFile, newer)],
            [newer], [down], [Note(InfoNewestRemoteWon)]);
        yield return FromBase("A07DifferentFileEdits", [before], [Put(Local, Edit, pc), Put(Remote, Edit, newer)],
            [newer], [down], [Note(InfoNewestRemoteWon)]);
        yield return FromBase("A07TwoKindFlipsToDifferentFiles", [folder],
            [Put(Local, ReplaceFolderWithFile, pc), Put(Remote, ReplaceFolderWithFile, newer)], [newer], [down], [Note(InfoNewestRemoteWon)]);
        yield return Row("A34SameSizeSameSecond", Start([pc], [db]), [], [pc], [], remote: [db], sameStamp: [Item], basedUnread: [Item]);
        yield return Row("A34DifferentSizeSameSecond", Start([pc], [File(Item, 3, 4)]), [], [pc], [up], [Note(InfoTiePcWon)]);
        TreeEntry unreliable = pc with { Modified = DateTimeOffset.FromFileTime(0) };
        yield return Row("A34UntrustedTime", Start([unreliable], [newer]), [], [unreliable], [up], [Note(InfoTiePcWon)]);
        TreeEntry laterFolder = folder with { Modified = Late };
        ExpectedEffect removePc = Effect(Local, DeleteLocal, Item), createPc = Effect(Local, CreateLocalFolder, Item);
        ExpectedEffect removeDb = Effect(Remote, DeleteRemote, Item);
        yield return Row("A34FileFolderNewest", Start([pc], [laterFolder]), [], [laterFolder], [removePc, createPc], [Note(InfoNewestRemoteWon)]);
        yield return FromBase("KeptVersions.File", [before], tie, [pc], [up], [Note(InfoTiePcWon)]);
        yield return Row("KeptVersions.Folder", Start([pc], [folder, child]), [], [pc], [removeDb, up], [Note(InfoTiePcWon)]);
        TreeEntry laterPc = pc with { Modified = Late };
        foreach (string id in new[] { "A04FileOnPcFolderOnCloud", "A04ChildBoundAtAbandonedLabel" })
            yield return Row(id, Start([laterPc], [folder, child]), [], [laterPc], [removeDb, up], [Note(InfoNewestPcWon)]);
        foreach (string id in new[] { "A04FolderOnPcFileOnCloud", "A04FreshLabelCompletionRebindsChild" })
            yield return Row(id, Start([laterFolder, child], [db]), [], [laterFolder, child],
                [removeDb, Effect(Remote, CreateRemoteFolder, Item), Effect(Remote, Upload, child.Path)], [Note(InfoNewestPcWon)]);
    }

    private static string Hash(byte[] bytes)
    {
        using var hash = new global::SyncShark.Dropbox.ContentHash();
        hash.Append(bytes);
        return hash.Finish();
    }

    private static IEnumerable<CaseRow> FirstSync()
    {
        TreeEntry pc = File(Item, 1), db = File(Item, 2) with { Modified = Late }, folder = Dir(Item), child = File("item/child", 3);
        ExpectedEffect up = Effect(Remote, Upload, Item), down = Effect(Local, Download, Item), recycle = Effect(Local, DeleteLocal, Item);
        ExpectedEffect publishFolder = Effect(Remote, CreateRemoteFolder, Item);
        yield return Row("FirstRun.NewestWins", Start([pc], [db]), [], [db], [down], [Note(InfoNewestRemoteWon)]);
        yield return Row("FirstRun.LocalWins", Start([pc], [db], FirstRunPolicy.LocalWins), [], [pc], [up]);
        TreeEntry laterPc = pc with { Modified = Late }, earlyDb = db with { Modified = Early };
        yield return Row("FirstRun.DropboxWins", Start([laterPc], [earlyDb], FirstRunPolicy.DropboxWins), [], [earlyDb], [down]);
        yield return Row("A34FileFolderPcWins", Start([pc], [folder], FirstRunPolicy.LocalWins), [], [pc], [Effect(Remote, DeleteRemote, Item), up]);
        yield return Row("A34FileFolderDropboxWins", Start([pc], [folder], FirstRunPolicy.DropboxWins), [], [folder], [recycle, Effect(Local, CreateLocalFolder, Item)]);
        yield return Row("FolderCapitals", Start([Dir("Folder")], [Dir("folder")]), [], [Dir("Folder")], [], [Note(InfoCapitalsDiffer, "Folder")], [Dir("folder")]);
        yield return Row("FirstSyncStampMatch", Start([pc], [pc]), [], [pc], [], basedUnread: [Item]);
        var matching = new DeletionRecord(true, Late, Hash(pc.Bytes!));
        StartState Deleted(TreeEntry[] local, DeletionRecord proof, string key = Item, PairRules? rules = null, TreeEntry[]? remote = null) =>
            Start(local, remote ?? [], deletions: new() { [key] = proof }, rules: rules);
        foreach (var (id, proof) in new[] {
            ("A35DifferentDeletedHash", matching with { LastHash = Hash(db.Bytes!) }), ("A35EarlierDelete", matching with { DeletedAt = Early.AddSeconds(-1) }),
            ("A35MissingTime", matching with { DeletedAt = null }), ("A35MalformedTime", matching with { DeletedAt = null }),
            ("A35MissingHash", matching with { LastHash = null }), ("A35MalformedHash", matching with { LastHash = "invalid" }),
            ("L116MissingDeletionEvidence", matching with { IsDeleted = false }) })
            yield return Row(id, Deleted([pc], proof), [], [pc], [up]);
        var uncertain = Deleted([pc], matching);
        yield return Row("A35InsideOffsetUncertainty", uncertain with { Pairs = [uncertain.Pairs[0] with { Clock = (TimeSpan.Zero, Late - Early) }] }, [], [pc], [up]);
        var folderGone = new DeletionRecord(true, null, null);
        TreeEntry other = File("other", 4);
        foreach (bool isFolder in new[] { false, true })
        foreach (bool measured in new[] { false, true })
        {
            string kind = isFolder ? "Folder" : "File", clock = measured ? "Measured" : "Unmeasured";
            var start = Deleted([isFolder ? folder : pc, other], isFolder ? folderGone : matching, remote: [other]);
            if (!measured) start = start with { Pairs = [start.Pairs[0] with { Clock = null }] };
            bool removed = isFolder || measured;
            yield return Row($"FirstDeleted.{kind}.{clock}", start, [], removed ? [other] : [pc, other], [removed ? recycle : up]);
        }
        yield return Row("FirstSyncDeletedNameProbe", Deleted([folder, child, other], matching with { LastHash = Hash(child.Bytes!) }, child.Path, remote: [folder]),
            [], [folder, other], [Effect(Local, DeleteLocal, child.Path), Effect(Remote, Upload, other.Path)]);
        PairRules ignoredFile = new([], [new(IgnoreRule.KindName.FileName, "child")]);
        PairRules ignoredFolder = new([], [new(IgnoreRule.KindName.FolderName, "cache")]);
        yield return Row("FirstSyncDeletedEmptyFolder", Deleted([folder], folderGone), [], [], [recycle]);
        yield return Row("A36IgnoredFileOnly", Deleted([folder, child], folderGone, rules: ignoredFile), [], [], [recycle]);
        yield return Row("A36IgnoredFolderWithContent", Deleted([folder, Dir("item/cache"), File("item/cache/x", 5)], folderGone, rules: ignoredFolder), [], [], [recycle]);
        TreeEntry sub = Dir("item/sub");
        yield return Row("A36NestedEmptyFolders", Start([folder, sub], [], deletions: new() { [Item] = folderGone, [sub.Path] = folderGone }), [], [], [recycle]);
        yield return Row("A36EmptyChildWithoutDeletionRecord", Deleted([folder, sub], folderGone), [], [], [recycle]);
        yield return Row("A36OrdinaryFileInFolder", Deleted([folder, child], folderGone), [], [folder, child], [publishFolder, Effect(Remote, Upload, child.Path)], [Note(InfoFolderKept)]);
        yield return Row("A36ExcludedChild", Deleted([folder, child], folderGone, rules: new([new(Local, child.Path)], [])), [], [folder, child], [publishFolder], [Note(InfoFolderKept)], [folder]);
        TreeEntry link = Dir("item/link") with { Access = EntryAccess.ReparseLink, LinkTarget = "outside" };
        yield return Row("A36LinkedChild", Deleted([folder, link], folderGone), [],
            [folder, link], [publishFolder], [Note(InfoFolderKept), Note(FailSkipped, "item/link")], [folder], state: EndState.Failing);
        TreeEntry adjacent = Dir("item!"), survivor = File("item!/x", 6);
        yield return Row("A36InterleavedOrdinalSubtrees", Deleted([folder, child, adjacent, survivor], folderGone, rules: ignoredFile), [], [adjacent, survivor],
            [recycle, Effect(Remote, CreateRemoteFolder, adjacent.Path), Effect(Remote, Upload, survivor.Path)]);
    }

    private static IEnumerable<CaseRow> Moves()
    {
        TreeEntry file = File(Old, 1), moved = file with { Path = New };
        TreeEntry edited = File(Old, 2) with { Modified = Late }, movedEdit = edited with { Path = New };
        TreeEntry folder = Dir(Old), child = File("old/child", 3), newFolder = Dir(New), newChild = child with { Path = "new/child" };
        TreeEntry[] single = [file], tree = [folder, child], atNew = [newFolder, newChild];
        Stimulus move = Change(Local, Move, Old, New), rmove = Change(Remote, Move, Old, New);
        Stimulus dropChild = Change(Remote, Delete, child.Path), caseMove = Change(Local, RenameCase, Old, "OLD");
        ExpectedEffect moveRemote = Effect(Remote, MoveRemote, Old, New), moveLocal = Effect(Local, MoveLocal, Old, New);
        ExpectedEffect send = Effect(Remote, Upload, New), removeOld = Effect(Remote, DeleteRemote, Old);
        ExpectedEffect[] copyTree = [Effect(Remote, CreateRemoteFolder, New), Effect(Remote, Upload, newChild.Path), removeOld];
        ExpectedNotice moveEdited = Note(InfoMoveEdited, New);
        yield return FromBase("MoveOnly", single, [move], [moved], [moveRemote]);
        yield return FromBase("MoveAndEdit", single, [move, Put(Local, Edit, movedEdit)], [movedEdit], [moveRemote, send]);
        yield return FromBase("MoveAndDelete", single, [move, Change(Remote, Delete, Old)], [moved], [send]);
        yield return FromBase("MoveAndEditOpposite", single, [move, Put(Remote, Edit, edited)], [moved, edited], [send, Effect(Local, Download, Old)], [moveEdited]);
        yield return FromBase("DifferentDestinations", single, [Change(Local, Move, Old, "left"), Change(Remote, Move, Old, "right")],
            [file with { Path = "left" }, file with { Path = "right" }], [Effect(Remote, Upload, "left"), Effect(Local, Download, "right")], [Note(InfoMovedTwice, "left")]);
        TreeEntry caps = file with { Path = "OLD" }, title = file with { Path = "Old" };
        ExpectedEffect respell = Effect(Remote, RenameCaseRemote, Old, caps.Path);
        yield return FromBase("Capitals", single, [caseMove], [caps], [respell]);
        yield return FromBase("DifferentCapitals", single, [caseMove, Change(Remote, RenameCase, Old, title.Path)], [caps], [], [Note(InfoCapitalsDiffer, Old)], [title]);
        yield return FromBase("A27CloudOnlyCapitalRename", single, [Change(Remote, RenameCase, Old, caps.Path)], [caps],
            [Effect(Local, RenameCaseLocal, Old, caps.Path)], repairOnly: [Old]);
        yield return FromBase("MoveWithoutTransfer", single, [rmove], [moved], [moveLocal]);
        yield return FromBase("B212ReverseFolderMove", tree, [move with { Settle = true }, Change(Remote, Move, New, Old)], tree,
            [moveRemote, Effect(Local, MoveLocal, New, Old)]);
        yield return FromBase("B213StaleFolderBinding", tree, [rmove], atNew, [moveLocal]);
        foreach (string id in new[] { "A14MoveOutBeforeDeleteJournal", "A14MoveOutFirstSeenByRepair" })
        {
            CaseStep[] steps = [Change(Local, Move, child.Path, New), Change(Local, Delete, Old)];
            yield return FromBase(id, tree, id == "A14MoveOutFirstSeenByRepair" ? [.. steps, SettleBase] : steps,
                [child with { Path = New }], [Effect(Remote, MoveRemote, child.Path, New), removeOld]);
        }
        yield return FromBase("A14EarlierAncestorMoveBeforeDelete", [Dir("gone"), Dir("gone/old"), child with { Path = "gone/old/child" }],
            [Change(Local, Move, "gone/old", New), Change(Local, Delete, "gone")], atNew, [Effect(Remote, MoveRemote, "gone/old", New), Effect(Remote, DeleteRemote, "gone")]);
        yield return FromBase("A18OneSidedFolderMove", tree, [move], atNew, [moveRemote]);
        yield return FromBase("A18TombstoneUnreadAtFirstHop", tree, [move, SettleBase], atNew, [moveRemote]);
        TreeEntry upperFolder = Dir("OLD"), upperChild = child with { Path = "OLD/child" };
        yield return FromBase("A18TombstoneUnreadAtCaseHop", tree, [caseMove], [upperFolder, upperChild], [respell]);
        yield return FromBase("A18TombstoneQueuedAtCaseHop", tree, [caseMove, dropChild], [upperFolder], [respell, Effect(Local, DeleteLocal, upperChild.Path)]);
        yield return FromBase("A18SecondMoveBeforeFirstCloudReport", tree, [Change(Local, Move, Old, "middle"), Change(Local, Move, "middle", New)], atNew, [moveRemote]);
        TreeEntry replacement = File(child.Path, 4) with { Modified = Late };
        yield return FromBase("A18OldNameReused", tree, [move, dropChild, Put(Remote, CreateFile, replacement)],
            [.. atNew, folder, replacement], [Effect(Remote, CreateRemoteFolder, New), Effect(Remote, Upload, newChild.Path), Effect(Local, CreateLocalFolder, Old), Effect(Local, Download, child.Path)], [moveEdited]);
        TreeEntry changedChild = File(newChild.Path, 5) with { Modified = Late };
        yield return FromBase("A18PcChildAlsoEdited", tree, [move, Put(Local, Edit, changedChild), dropChild], [newFolder, changedChild], copyTree, [moveEdited]);
        TreeEntry keep = File("unrelated", 7), occupant = File("new/other", 8);
        CaseStep[] merge = [Put(Remote, CreateFolder, newFolder), Put(Remote, CreateFile, occupant), move];
        ExpectedEffect[] merged = [Effect(Remote, Upload, newChild.Path), Effect(Local, Download, occupant.Path), removeOld];
        yield return FromBase("MoveOrMergeDestination", tree, merge, [.. atNew, occupant], merged);
        yield return FromBase("SourceCleanup", [.. tree, keep], merge, [.. atNew, occupant, keep], merged);
        yield return FromBase("MappedRangeBeforeRepath", tree, [move, rmove, SettleBase], atNew, [], [Note(InfoMovedTwice, New)]);
        yield return FromBase("OccupiedDestination.File", single, [Put(Remote, CreateFile, moved), move], [moved], [removeOld]);
        yield return FromBase("OccupiedDestination.Folder", tree, merge, [.. atNew, occupant], merged);
        TreeEntry a = File("a", 1), b = File("b", 2);
        CaseStep[] chain = [Change(Local, Move, "b", "c"), Change(Local, Move, "a", "b")];
        foreach (string id in new[] { "A33DepartureBeforeArrival", "A33NoReciprocalWait" })
            yield return FromBase(id, [a, b], chain, [a with { Path = "b" }, b with { Path = "c" }],
                [Effect(Remote, MoveRemote, "b", "c"), Effect(Remote, MoveRemote, "a", "b")]);
        TreeEntry changed = File("b/child", 4) with { Modified = Late };
        yield return FromBase("A33EarlierPrerequisiteBeforeDeparture", [a, Dir("b"), File(changed.Path, 3)], [Put(Local, Edit, changed), .. chain],
            [a with { Path = "b" }, Dir("c"), changed with { Path = "c/child" }], [Effect(Remote, MoveRemote, "b", "c"), Effect(Remote, MoveRemote, "a", "b"), Effect(Remote, Upload, "c/child")]);
        yield return FromBase("ByIdCase", single, [Change(Local, HardLink, Old, "alias") with { Settle = true }, caseMove],
            [caps, file with { Path = "alias" }], [Effect(Remote, Upload, "alias"), respell]);
        yield return FromBase("A18HardLinkedChildInPair", tree, [Change(Local, HardLink, child.Path, "alias") with { Settle = true }, move],
            [.. atNew, child with { Path = "alias" }], [Effect(Remote, Upload, "alias"), moveRemote]);
        yield return FromBase("A18HardLinkedChildOutsidePair", tree, [Change(Local, HardLink, child.Path, "outside"), move],
            [.. atNew, child with { Path = "outside" }], [moveRemote], remote: atNew, rules: new([new(Local, "outside")], []));
        yield return FromBase("MoveRefusalSubdivide", tree, [new InjectFault(A, new(nameof(IRemoteWriter.MoveAsync), 0, 1, Fakes.FaultKind.TooManyFiles)), move], atNew, copyTree);
        yield return FromBase("PathOnlyDeleteUnderRename.B255", tree, [move, dropChild], atNew, copyTree, [moveEdited]);
        yield return FromBase("A18TombstoneQueuedAtFirstHop", tree, [move, dropChild, SettleBase], atNew, copyTree, [moveEdited]);
        TreeEntry sameStamp = File(Old, 9);
        yield return FromBase("A05SameIdSizeMtimeWriteAfterPublication", single, [Put(Local, EditKeepingSizeAndTime, sameStamp)], [sameStamp], [], remote: single, sameStamp: [Old]);
        yield return FromBase("FolderReplacedByRemoteFile", tree, [Put(Remote, ReplaceFolderWithFile, edited)], [edited], [Effect(Local, Download, Old)]);
        yield return FromBase("FileReplacedByPcFolder", single, [Put(Local, ReplaceFileWithFolder, folder), Put(Local, CreateFile, child)], tree,
            [removeOld, Effect(Remote, CreateRemoteFolder, Old), Effect(Remote, Upload, child.Path)]);
    }
}
