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
        // Fixed id: the exporter must produce identical JSON on every run (a per-user shell registration id is not per fixture).
        const string id = "0123456789abcdef0123456789abcdef";
        yield return new("OnlineOnly", WorldKind.Single, Start([], [], rules: new([], [], NewFilesOnlineOnly: true), pair: id), [],
            [new(id, EndState.Converged, [], [], [], [], [])],
            Random: new(RandomFamily.OnlineOnly, []));
        foreach (var family in new[] { RandomFamily.Conflicts, RandomFamily.FirstSync, RandomFamily.Moves })
        {
            var a = Start([], []).Pairs[0];
            ExpectedPair end = new(A, EndState.Converged, [], [], [], [], []);
            var shared = family == RandomFamily.FirstSync ? new[] { Dir("Child") } : [];
            yield return new(family.ToString(), WorldKind.Nested, new(shared, [a with { RemoteTree = shared }, a with { Pair = "B" }]), [],
                [end, end with { Pair = "B" }], Random: new(family, []));
        }
    }

    public static IEnumerable<CaseRow> FolderOperations()
    {
        TreeEntry[] tree = [Dir(Old), File("old/a", 1), File("old/b", 2), Dir("old/sub"), File("old/sub/c", 3), File("keep", 9)];
        TreeEntry[] atNew = [Dir(New), File("new/a", 1), File("new/b", 2), Dir("new/sub"), File("new/sub/c", 3), File("keep", 9)];
        TreeEntry[] gone = [File("keep", 9)];
        TreeEntry edited = File("old/a", 7, 7) with { Modified = Late }, added = File("old/extra", 8) with { Modified = Late };
        // A pending child tombstone can make the folder delete run per file instead.
        yield return FromBase("R.ChildGoneBothThenPcFolderDelete", tree, [Change(Remote, Delete, "old/sub/c"), Change(Local, Delete, Old)], gone, []);
        yield return FromBase("R.ChildGoneBothThenCloudFolderDelete", tree, [Change(Local, Delete, "old/sub/c"), Change(Remote, Delete, Old)], gone, []);
        yield return FromBase("R.ChildGoneBothThenPcFolderMove", tree, [Change(Remote, Delete, "old/sub/c"), Change(Local, Move, Old, New)], atNew, [], [Note(InfoMoveDeleted, "new/sub/c")]);
        TreeEntry[] two(string x, string y) => [Dir(x), File(x + "/1", 1), File(x + "/2", 2), Dir(y), File(y + "/3", 3), File(y + "/4", 4), File("keep", 9)];
        yield return FromBase("R.TwoFolderRenamesPc", two("aaa", "bbb"), [Change(Local, Move, "aaa", "ccc"), Change(Local, Move, "bbb", "ddd")], two("ccc", "ddd"), [Effect(Remote, MoveRemote, "aaa", "ccc"), Effect(Remote, MoveRemote, "bbb", "ddd")]);
        yield return FromBase("R.OneFolderRenamePc", two("aaa", "bbb"), [Change(Local, Move, "aaa", "ccc")], two("ccc", "bbb"), [Effect(Remote, MoveRemote, "aaa", "ccc")]);
        yield return FromBase("Q.PcFolderMoveCloudFolderDelete", tree, [Change(Remote, Delete, Old), Change(Local, Move, Old, New)], atNew, [], [Note(InfoMoveDeleted, "new")]);
        yield return FromBase("Q.CloudFolderMovePcFolderDelete", tree, [Change(Local, Delete, Old), Change(Remote, Move, Old, New)], atNew, [], [Note(InfoMoveDeleted, "new")]);
        yield return FromBase("Q.PcFileMoveCloudFileDelete", tree, [Change(Remote, Delete, "old/a"), Change(Local, Move, "old/a", "old/sub/a")], [Dir(Old), File("old/b", 2), Dir("old/sub"), File("old/sub/a", 1), File("old/sub/c", 3), File("keep", 9)], [], [Note(InfoMoveDeleted, "old/sub/a")])
            // The held tombstone page lands only once the PC move is observed, so one turn decides both legs.
            with { ContinuationLatency = TimeSpan.FromMilliseconds(1) };
        yield return FromBase("Q.ChildGoneBothThenCloudFolderMove", tree, [Change(Local, Delete, "old/sub/c"), Change(Remote, Move, Old, New)], atNew, [], [Note(InfoMoveDeleted, "new/sub/c")]);
        yield return FromBase("Q.ChildEditedCloudThenPcFolderDelete", tree, [Put(Remote, Edit, edited), Change(Local, Delete, "old/sub/c"), Change(Local, Delete, Old)], [Dir(Old), edited, File("keep", 9)], []);
        yield return FromBase("P.DeletePc", tree, [Change(Local, Delete, Old)], gone, [Effect(Remote, DeleteRemote, Old)]);
        yield return FromBase("P.DeleteCloud", tree, [Change(Remote, Delete, Old)], gone, [Effect(Local, DeleteLocal, Old)]);
        yield return FromBase("P.RenamePc", tree, [Change(Local, Move, Old, New)], atNew, [Effect(Remote, MoveRemote, Old, New)]);
        var renameCloud = FromBase("P.RenameCloud", tree, [Change(Remote, Move, Old, New)], atNew, [Effect(Local, MoveLocal, Old, New)]) with { ContinuationLatency = TimeSpan.FromMilliseconds(1) };
        yield return renameCloud;
        yield return renameCloud with { Id = "P.RenameCloudChildrenFirst", ChildrenFirstTombstones = true };
        yield return FromBase("P.R2Converges", tree, [new BeforeRemoteMove(A, "old/b"), Change(Local, Move, Old, New)], atNew.Where(x => x.Path != "new/b").ToArray(), [Effect(Remote, MoveRemote, Old, New), Effect(Local, DeleteLocal, "new/b")]);
        yield return FromBase("P.DeletePcEditCloud", tree, [Put(Remote, Edit, edited), Change(Local, Delete, Old)], [Dir(Old), edited, File("keep", 9)], []);
        yield return FromBase("P.DeleteCloudEditPc", tree, [Put(Local, Edit, edited), Change(Remote, Delete, Old)], [Dir(Old), edited, File("keep", 9)], []);
        yield return FromBase("P.DeletePcAddCloud", tree, [Put(Remote, CreateFile, added), Change(Local, Delete, Old)], [Dir(Old), added, File("keep", 9)], []);
        yield return FromBase("P.DeleteCloudAddPc", tree, [Put(Local, CreateFile, added), Change(Remote, Delete, Old)], [Dir(Old), added, File("keep", 9)], []);
        TreeEntry[] big(string d) => [Dir(d), File(d + "/1", 1), File(d + "/2", 2), File(d + "/3", 3), File(d + "/4", 4), File(d + "/5", 5), File(d + "/6", 6)];
        yield return FromBase("P.RenameFromFirst", big("aaa"), [Change(Local, Move, "aaa", "zzz")], big("zzz"), [Effect(Remote, MoveRemote, "aaa", "zzz")]);
        yield return FromBase("P.RenameToFirst", big("zzz"), [Change(Local, Move, "zzz", "aaa")], big("aaa"), [Effect(Remote, MoveRemote, "zzz", "aaa")]);
        yield return FromBase("P.RenameFromFirstCloud", big("aaa"), [Change(Remote, Move, "aaa", "zzz")], big("zzz"), [Effect(Local, MoveLocal, "aaa", "zzz")]);
        yield return FromBase("P.RenameToFirstCloud", big("zzz"), [Change(Remote, Move, "zzz", "aaa")], big("aaa"), [Effect(Local, MoveLocal, "zzz", "aaa")]);
        TreeEntry w = File("old/w", 8) with { Modified = Late }, gone2 = File("keep", 9);
        foreach (var side in new[] { Local, Remote }) {
            var tag = side == Local ? "Pc" : "Cloud";
            yield return FromBase("P.FolderRecreated" + tag, tree, [Change(side, Delete, Old), Put(side, CreateFolder, Dir(Old)), Put(side, CreateFile, w)], [Dir(Old), w, gone2], []);
            yield return FromBase("P.FolderToFile" + tag, tree, [Put(side, ReplaceFolderWithFile, File(Old, 5) with { Modified = Late })], [File(Old, 5) with { Modified = Late }, gone2], []);
            yield return FromBase("P.MergeByHand" + tag, [.. tree, Dir("dir2")], [Change(side, Move, "old/a", "dir2/a"), Change(side, Delete, Old)], [Dir("dir2"), File("dir2/a", 1), gone2], []);
            yield return FromBase("P.MoveIntoFolder" + tag, [.. tree, Dir("dir2")], [Change(side, Move, Old, "dir2/old")], [Dir("dir2"), Dir("dir2/old"), File("dir2/old/a", 1), File("dir2/old/b", 2), Dir("dir2/old/sub"), File("dir2/old/sub/c", 3), gone2], [Effect(side == Local ? Remote : Local, side == Local ? MoveRemote : MoveLocal, Old, "dir2/old")]);
            yield return FromBase("P.RenameThenReuse" + tag, tree, [Change(side, Move, Old, New), Put(side, CreateFolder, Dir(Old)), Put(side, CreateFile, w)], [.. atNew, Dir(Old), w], []);
        }
        TreeEntry newEdit = File("new/a", 7, 7) with { Modified = Late };
        yield return FromBase("Download.ParentRenamed", tree, [new DuringDownload(Change(Local, Move, Old, New)), Put(Remote, Edit, edited)], [..atNew, Dir(Old), edited], []) with { CheckNotices = false };
        yield return FromBase("Download.ParentDeleted", tree, [new DuringDownload(Change(Local, Delete, Old)), Put(Remote, Edit, edited)], [Dir(Old), edited, File("keep", 9)], []) with { CheckNotices = false };
        yield return FromBase("P.RenamePcEditCloud", tree, [Put(Remote, Edit, edited), Change(Local, Move, Old, New)], [..atNew, Dir(Old), edited], []) with { CheckNotices = false };
        yield return FromBase("P.RenamePcThenEditPc", tree, [Change(Local, Move, Old, New), Put(Local, Edit, newEdit)], [Dir(New), newEdit, File("new/b", 2), Dir("new/sub"), File("new/sub/c", 3), File("keep", 9)], []);
        yield return FromBase("P.RenamePcThenDeleteChildPc", tree, [Change(Local, Move, Old, New), Change(Local, Delete, "new/b")], [Dir(New), File("new/a", 1), Dir("new/sub"), File("new/sub/c", 3), File("keep", 9)], []);
        yield return FromBase("P.RenamePcThenAddPc", tree, [Change(Local, Move, Old, New), Put(Local, CreateFile, File("new/extra", 8))], [.. atNew, File("new/extra", 8)], []);
    }

    private const string A = "A", Item = "item", Old = "old", New = "new";
    private static readonly DateTimeOffset Early = DateTimeOffset.UnixEpoch.AddDays(1), Late = Early.AddSeconds(1);
    private static TreeEntry File(string path, params byte[] bytes) => new(path, bytes, Early);
    private static TreeEntry Dir(string path) => new(path, null, Early);
    private static Stimulus Change(Side side, StimulusKind op, string path, string? to = null) => new(A, side, op, path, to);
    private static Stimulus Put(Side side, StimulusKind op, TreeEntry item) => new(A, side, op, item.Path, Bytes: item.Bytes, Modified: item.Modified);
    private static ExpectedEffect Effect(Side side, Op op, string path, string? target = null) => new(side, op, path, target);
    private static ExpectedNotice Note(TextKey key, string path = Item) => new(path, key);
    private static readonly Stimulus RepairSettled = new(A, Local, Repair, "", Settle: true);

    private static StartState Start(TreeEntry[] pc, TreeEntry[] remote, FirstRunPolicy policy = FirstRunPolicy.NewestWins,
        Dictionary<string, DeletionRecord>? deletions = null, PairRules? rules = null, string pair = A) => new(pc,
        [new(pair, remote, null, deletions ?? [], policy, Rules: rules, Clock: (TimeSpan.Zero, TimeSpan.Zero))]);

    private static CaseRow Row(string id, StartState start, CaseStep[] steps, TreeEntry[] pc, ExpectedEffect[] effects,
        ExpectedNotice[]? notices = null, TreeEntry[]? remote = null, string[]? repairOnly = null,
        EndState state = EndState.Converged, string[]? sameStamp = null, string[]? basedUnread = null) => new(id, WorldKind.Single, start, steps,
        [new(A, state, pc, remote ?? pc, effects, notices ?? [], repairOnly ?? [], SameStamp: sameStamp, BasedWithoutNeedHash: basedUnread)]);

    private static CaseRow Dropped(string id, string reason) => new(id, WorldKind.Single, Start([], []), [], [], reason);

    private static CaseRow KindDiffers(string id, TreeEntry[] pc, TreeEntry[] remote, FirstRunPolicy policy = FirstRunPolicy.NewestWins) =>
        Row(id, Start(pc, remote, policy), [], policy == FirstRunPolicy.DropboxWins ||
            policy == FirstRunPolicy.NewestWins && remote[0].Modified > pc[0].Modified ? remote : pc, [],
            policy == FirstRunPolicy.NewestWins ? [Note(InfoTiePcWon)] : null);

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
        var flips = Start([pc], [newer]);
        yield return Row("A07TwoKindFlipsToDifferentFiles", flips with { Pairs = [flips.Pairs[0] with { FirstSyncDone = true,
            BaseRows = new Dictionary<string, BaseFacts> { [Item] = new(true, null, null, null, null, null, null, null, null) } }] }, [], [newer], [down], [Note(InfoNewestRemoteWon)]);
        yield return Row("A34SameSizeSameSecond", Start([pc], [db]), [], [pc], [], remote: [db]);
        yield return Row("A34DifferentSizeSameSecond", Start([pc], [File(Item, 3, 4)]), [], [pc], [up], [Note(InfoTiePcWon)]);
        TreeEntry unreliable = pc with { Modified = DateTimeOffset.FromFileTime(0) };
        yield return Row("A34UntrustedTime", Start([unreliable], [newer]), [], [unreliable], [up], [Note(InfoTiePcWon)]);
        TreeEntry laterFolder = folder with { Modified = Late };
        yield return Row("A34FileFolderNewest", Start([pc], [folder]), [], [pc], [], [Note(InfoTiePcWon)]);
        yield return Dropped("KeptVersions.File", "A03EqualTrustedTimes covers the same conflict.");
        yield return KindDiffers("KeptVersions.Folder", [pc], [folder, child]);
        yield return KindDiffers("A04FileOnPcFolderOnCloud", [pc with { Modified = Late }], [folder, child]);
        yield return KindDiffers("A04FileOnPcFolderOnCloudEmptySubfolder", [pc with { Modified = Late }], [folder, Dir("item/sub")]);
        yield return KindDiffers("A04FileOnPcFolderOnCloudNestedFile", [pc with { Modified = Late }], [folder, Dir("item/sub"), File("item/sub/child", 4)]);
        yield return Dropped("A04ChildBoundAtAbandonedLabel", "A04FileOnPcFolderOnCloud covers the conflict; there is no labelled copy.");
        yield return KindDiffers("A04FolderOnPcFileOnCloud", [laterFolder, child], [db]);
        yield return Dropped("A04FreshLabelCompletionRebindsChild", "A04FolderOnPcFileOnCloud covers the conflict; there is no labelled copy.");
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
        yield return KindDiffers("A34FileFolderPcWins", [pc], [folder], FirstRunPolicy.LocalWins);
        yield return KindDiffers("A34FileFolderDropboxWins", [pc], [folder], FirstRunPolicy.DropboxWins);
        yield return Row("FolderCapitals", Start([Dir("Folder")], [Dir("folder")]), [], [Dir("Folder")], [], remote: [Dir("folder")]);
        yield return Row("FirstSyncStampMatch", Start([pc], [pc]), [], [pc], [], basedUnread: [Item]);
        var matching = new DeletionRecord(true, Late, Hash(pc.Bytes!));
        StartState Deleted(TreeEntry[] local, DeletionRecord proof, string key = Item, PairRules? rules = null, TreeEntry[]? remote = null) =>
            Start(local, remote ?? [], deletions: new() { [key] = proof }, rules: rules);
        foreach (var (id, proof) in new[] {
            ("A35DifferentDeletedHash", matching with { LastHash = Hash(db.Bytes!) }), ("A35EarlierDelete", matching with { DeletedAt = Early.AddSeconds(-1) }),
            ("A35MissingTime", matching with { DeletedAt = null }),
            ("A35MissingHash", matching with { LastHash = null }), ("A35MalformedHash", matching with { LastHash = "invalid" }),
            ("L116MissingDeletionEvidence", matching with { IsDeleted = false }) })
            yield return Row(id, Deleted([pc], proof), [], [pc], [up]);
        yield return Dropped("A35MalformedTime", "DeletedHistoryChecks covers malformed wire timestamps; A35MissingTime covers the parsed result.");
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
        yield return Row("A36NestedEmptyFolders", Start([folder, sub], [], deletions: new() { [Item] = folderGone, [sub.Path] = folderGone }), [], [], [Effect(Local, DeleteLocal, sub.Path), recycle]);
        yield return Row("A36EmptyChildWithoutDeletionRecord", Deleted([folder, sub], folderGone), [], [folder, sub],
            [publishFolder, Effect(Remote, CreateRemoteFolder, sub.Path)]);
        yield return Row("A36OrdinaryFileInFolder", Deleted([folder, child], folderGone), [], [folder, child], [publishFolder, Effect(Remote, Upload, child.Path)]);
        yield return Row("A36ExcludedChild", Deleted([folder, child], folderGone, rules: new([new(child.Path)], [])), [], [folder, child], [publishFolder], [Note(InfoFolderKept)], [folder]);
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
        yield return FromBase("MoveAndDelete", single, [move, Change(Remote, Delete, Old)], [moved], [send], [Note(InfoMoveDeleted, New)]);
        yield return FromBase("MoveAndEditOpposite", single, [move, Put(Remote, Edit, edited)], [moved, edited], [send, Effect(Local, Download, Old)], [moveEdited]);
        // Both users move the baseline file before either move propagates. Settle advances the fake clock only after the local move.
        yield return FromBase("DifferentDestinations", single, [Change(Remote, Move, Old, "right"), Change(Local, Move, Old, "left")],
            [file with { Path = "left" }, file with { Path = "right" }], [Effect(Remote, Upload, "left"), Effect(Local, Download, "right")], [Note(InfoMovedTwice, "left")])
            with { ContinuationLatency = TimeSpan.FromMilliseconds(1) };
        TreeEntry caps = file with { Path = "OLD" }, title = file with { Path = "Old" };
        ExpectedEffect respell = Effect(Remote, RenameCaseRemote, Old, caps.Path);
        yield return FromBase("Capitals", single, [caseMove], [caps], [respell]);
        var diverged = Start([caps], [title]);
        var baseline = new BaseFacts(false, null, file.Bytes!.LongLength, file.Modified!.Value.UtcTicks, null, null, Hash(file.Bytes), file.Bytes.LongLength, file.Modified.Value.ToUnixTimeSeconds());
        yield return Row("DifferentCapitals", diverged with { Pairs = [diverged.Pairs[0] with { FirstSyncDone = true, BaseRows = new Dictionary<string, BaseFacts> { [Old] = baseline } }] }, [], [caps], [], [Note(InfoCapitalsDiffer, Old)], [title]);
        yield return FromBase("A27CloudOnlyCapitalRename", single, [Change(Remote, RenameCase, Old, caps.Path), RepairSettled], [caps],
            [Effect(Local, RenameCaseLocal, Old, caps.Path)], repairOnly: [Old]);
        yield return FromBase("MoveWithoutTransfer", single, [rmove], [moved], [moveLocal]);
        yield return FromBase("B212ReverseFolderMove", tree, [move with { Settle = true }, Change(Remote, Move, New, Old)], tree,
            [moveRemote, Effect(Local, MoveLocal, New, Old)]);
        yield return FromBase("B213StaleFolderBinding", tree, [rmove], atNew, [moveLocal]);
        foreach (string id in new[] { "A14MoveOutBeforeDeleteJournal", "A14MoveOutFirstSeenByRepair" })
        {
            CaseStep[] steps = [Change(Local, Move, child.Path, New), Change(Local, Delete, Old)];
            yield return FromBase(id, tree, id == "A14MoveOutFirstSeenByRepair" ? [.. steps, RepairSettled] : steps,
                [child with { Path = New }], [Effect(Remote, MoveRemote, child.Path, New), removeOld]);
        }
        yield return FromBase("A14EarlierAncestorMoveBeforeDelete", [Dir("gone"), Dir("gone/old"), child with { Path = "gone/old/child" }],
            [Change(Local, Move, "gone/old", New), Change(Local, Delete, "gone")], atNew, [Effect(Remote, MoveRemote, "gone/old", New), Effect(Remote, DeleteRemote, "gone")]);
        yield return FromBase("A18OneSidedFolderMove", tree, [move], atNew, [moveRemote]);
        yield return FromBase("A18TombstoneUnreadAtFirstHop", tree, [move, RepairSettled], atNew, [moveRemote]);
        TreeEntry upperFolder = Dir("OLD"), upperChild = child with { Path = "OLD/child" };
        yield return FromBase("A18TombstoneUnreadAtCaseHop", tree, [caseMove], [upperFolder, upperChild], [respell]);
        yield return FromBase("A18TombstoneQueuedAtCaseHop", tree, [caseMove, dropChild], [upperFolder], [respell, Effect(Local, DeleteLocal, upperChild.Path)]);
        yield return FromBase("A18SecondMoveBeforeFirstCloudReport", tree, [Change(Local, Move, Old, "middle"), Change(Local, Move, "middle", New)], atNew, [moveRemote]);
        TreeEntry replacement = File(child.Path, 4) with { Modified = Late };
        yield return FromBase("A18OldNameReused", tree, [move, dropChild, Put(Remote, CreateFile, replacement)],
            [.. atNew, folder, replacement], [Effect(Remote, CreateRemoteFolder, New), Effect(Remote, Upload, newChild.Path), Effect(Local, CreateLocalFolder, Old), Effect(Local, Download, child.Path)]);
        TreeEntry changedChild = File(newChild.Path, 5) with { Modified = Late };
        yield return FromBase("A18PcChildAlsoEdited", tree, [move, Put(Local, Edit, changedChild), dropChild], [newFolder, changedChild], copyTree);
        TreeEntry keep = File("unrelated", 7), occupant = File("new/other", 8);
        CaseStep[] merge = [Put(Remote, CreateFolder, newFolder), Put(Remote, CreateFile, occupant), move];
        ExpectedEffect[] merged = [Effect(Remote, Upload, newChild.Path), Effect(Local, Download, occupant.Path), removeOld];
        yield return FromBase("MoveOrMergeDestination", tree, merge, [.. atNew, occupant], merged);
        yield return FromBase("SourceCleanup", [.. tree, keep], merge, [.. atNew, occupant, keep], merged);
        yield return FromBase("MappedRangeBeforeRepath", tree, [move, rmove, RepairSettled], atNew, []);
        yield return FromBase("OccupiedDestination.File", single, [Put(Remote, CreateFile, moved), move], [moved], [removeOld]);
        yield return Dropped("OccupiedDestination.Folder", "MoveOrMergeDestination covers the occupied folder.");
        yield return Dropped("A33NoReciprocalWait", "Moves covers convergence for unclear moves.");
        yield return FromBase("ByIdCase", single, [Change(Local, HardLink, Old, "alias") with { Settle = true }, caseMove],
            [caps, file with { Path = "alias" }], [Effect(Remote, Upload, "alias"), respell]);
        yield return FromBase("A18HardLinkedChildInPair", tree, [Change(Local, HardLink, child.Path, "alias") with { Settle = true }, move],
            [.. atNew, child with { Path = "alias" }], [Effect(Remote, Upload, "alias"), moveRemote]);
        yield return FromBase("A18HardLinkedChildOutsidePair", tree, [Change(Local, HardLink, child.Path, "outside") with { Settle = true }, move],
            [.. atNew, child with { Path = "outside" }], [moveRemote], remote: atNew, rules: new([new("outside")], []));
        yield return FromBase("MoveRefusalSubdivide", tree, [new InjectFault(A, new(nameof(IRemoteWriter.MoveAsync), 0, 1, Fakes.FaultKind.TooManyFiles)), move], atNew, [Effect(Remote, CreateRemoteFolder, New), Effect(Remote, MoveRemote, child.Path, newChild.Path), removeOld]);
        yield return FromBase("PathOnlyDeleteUnderRename.B255", tree, [move, dropChild], atNew, copyTree);
        yield return FromBase("A18TombstoneQueuedAtFirstHop", tree, [move, dropChild, RepairSettled], atNew, copyTree, [Note(InfoMoveDeleted, newChild.Path)]);
        yield return Dropped("A05SameIdSizeMtimeWriteAfterPublication", "Accepted limit: an in-place edit preserving identity, size and timestamp is not detected.");
        yield return FromBase("FolderReplacedByRemoteFile", tree, [Put(Remote, ReplaceFolderWithFile, edited)], [edited], [Effect(Local, Download, Old)]);
        yield return FromBase("FileReplacedByPcFolder", single, [Put(Local, ReplaceFileWithFolder, folder), Put(Local, CreateFile, child)], tree,
            [removeOld, Effect(Remote, CreateRemoteFolder, Old), Effect(Remote, Upload, child.Path)]);
    }
}
