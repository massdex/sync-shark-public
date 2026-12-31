using static SyncShark.Core.Contracts.Op;
using static SyncShark.Core.Contracts.Side;
using static SyncShark.Core.Contracts.TextKey;
using static SyncShark.Cases.Tests.Convergence.StimulusKind;

namespace SyncShark.Cases.Tests.Convergence;

/// <summary>Rows for conflicts, first syncs, moves and the random families.</summary>
public static class Cases
{
    /// <summary>Every row except the folder operations.</summary>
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

    /// <summary>Rows that move or delete whole folders.</summary>
    public static IEnumerable<CaseRow> FolderOperations()
    {
        TreeEntry[] tree = [Dir(Old), File("old/a", 1), File("old/b", 2), Dir("old/sub"), File("old/sub/c", 3), File("keep", 9)];
        TreeEntry[] atNew = [Dir(New), File("new/a", 1), File("new/b", 2), Dir("new/sub"), File("new/sub/c", 3), File("keep", 9)];
        TreeEntry[] gone = [File("keep", 9)];
        TreeEntry edited = File("old/a", 7, 7) with { Modified = Late }, added = File("old/extra", 8) with { Modified = Late };
        // A pending child tombstone can make the folder delete run per file instead.
        yield return Folder("Folder.ChildGoneBothThenPcFolderDelete", tree, [Change(Remote, Delete, "old/sub/c"), Change(Local, Delete, Old)], gone, []);
        yield return Folder("Folder.ChildGoneBothThenCloudFolderDelete", tree, [Change(Local, Delete, "old/sub/c"), Change(Remote, Delete, Old)], gone, []);
        yield return Folder("Folder.ChildGoneBothThenPcFolderMove", tree, [Change(Remote, Delete, "old/sub/c"), Change(Local, Move, Old, New)], atNew, [Effect(Remote, MoveRemote, "old/a", "new/a"), Effect(Remote, MoveRemote, "old/b", "new/b")], [Note(InfoMoveDeleted, "new/sub/c")]);
        TreeEntry[] two(string x, string y) => [Dir(x), File(x + "/1", 1), File(x + "/2", 2), Dir(y), File(y + "/3", 3), File(y + "/4", 4), File("keep", 9)];
        yield return Folder("Folder.TwoFolderRenamesPc", two("aaa", "bbb"), [Change(Local, Move, "aaa", "ccc"), Change(Local, Move, "bbb", "ddd")], two("ccc", "ddd"), [Effect(Remote, MoveRemote, "aaa", "ccc"), Effect(Remote, MoveRemote, "bbb", "ddd")]);
        yield return Folder("Folder.OneFolderRenamePc", two("aaa", "bbb"), [Change(Local, Move, "aaa", "ccc")], two("ccc", "bbb"), [Effect(Remote, MoveRemote, "aaa", "ccc")]);
        yield return Folder("Folder.PcFolderMoveCloudFolderDelete", tree, [Change(Remote, Delete, Old), Change(Local, Move, Old, New)], atNew, [], [Note(InfoMoveDeleted, "new")]);
        yield return Folder("Folder.CloudFolderMovePcFolderDelete", tree, [Change(Local, Delete, Old), Change(Remote, Move, Old, New)], atNew, [], [Note(InfoMoveDeleted, "new")]);
        yield return Folder("Folder.PcFileMoveCloudFileDelete", tree, [Change(Remote, Delete, "old/a"), Change(Local, Move, "old/a", "old/sub/a")], [Dir(Old), File("old/b", 2), Dir("old/sub"), File("old/sub/a", 1), File("old/sub/c", 3), File("keep", 9)], [], [Note(InfoMoveDeleted, "old/sub/a")])
            // The held tombstone page lands only once the PC move is observed, so one turn decides both legs.
            with { ContinuationLatency = TimeSpan.FromMilliseconds(1) };
        yield return Folder("Folder.ChildGoneBothThenCloudFolderMove", tree, [Change(Local, Delete, "old/sub/c"), Change(Remote, Move, Old, New)], atNew, [Effect(Local, MoveLocal, "old/a", "new/a"), Effect(Local, MoveLocal, "old/b", "new/b")], [Note(InfoMoveDeleted, "new/sub/c")]);
        yield return Folder("Folder.TouchedPcThenCloudFolderDelete", tree, [Put(Local, Edit, File("old/a", 1) with { Modified = Late }), Change(Remote, Delete, Old)], gone, []);
        yield return Folder("Folder.DeletePc", tree, [Change(Local, Delete, Old)], gone, []);
        yield return Folder("Folder.DeleteCloud", tree, [Change(Remote, Delete, Old)], gone, []);
        yield return Folder("Folder.RenamePc", tree, [Change(Local, Move, Old, New)], atNew, [Effect(Remote, MoveRemote, Old, New)]);
        var renameCloud = Folder("Folder.RenameCloud", tree, [Change(Remote, Move, Old, New)], atNew, [Effect(Local, MoveLocal, Old, New)]) with { ContinuationLatency = TimeSpan.FromMilliseconds(1) };
        yield return renameCloud;
        yield return renameCloud with { Id = "Folder.RenameCloudChildrenFirst", ChildrenFirstTombstones = true };
        foreach (var (id, op, file) in new[] { ("Folder.DeleteCloudEditPc", Edit, edited), ("Folder.DeleteCloudAddPc", CreateFile, added) })
        {
            var saved = Put(Local, op, file) with { Settle = true };
            var deleted = Change(Remote, Delete, Old);
            yield return Folder(id + ".DeletionFirst", tree, [CasesB.BeforeUpload(deleted), saved], [Dir(Old), file, File("keep", 9)], []);
            yield return Folder(id + ".UploadFirst", tree, [saved, deleted], gone, []);
        }
        foreach (var (id, op, file) in new[] { ("Folder.DeletePcEditCloud", Edit, edited), ("Folder.DeletePcAddCloud", CreateFile, added) })
        {
            var changed = Put(Remote, op, file);
            var deleted = Change(Local, Delete, Old);
            // The change waits for the clock, which runs only once the deletion on the PC was seen.
            yield return Folder(id + ".DeletionFirst", tree, [changed, deleted], [Dir(Old), file, File("keep", 9)], []) with { ContinuationLatency = TimeSpan.FromMilliseconds(1) };
            yield return Folder(id + ".DownloadFirst", tree, [changed with { Settle = true }, deleted], gone, []);
        }
        TreeEntry[] big(string d) => [Dir(d), File(d + "/1", 1), File(d + "/2", 2), File(d + "/3", 3), File(d + "/4", 4), File(d + "/5", 5), File(d + "/6", 6)];
        yield return Folder("Folder.RenameFromFirst", big("aaa"), [Change(Local, Move, "aaa", "zzz")], big("zzz"), [Effect(Remote, MoveRemote, "aaa", "zzz")]);
        yield return Folder("Folder.RenameToFirst", big("zzz"), [Change(Local, Move, "zzz", "aaa")], big("aaa"), [Effect(Remote, MoveRemote, "zzz", "aaa")]);
        yield return Folder("Folder.RenameFromFirstCloud", big("aaa"), [Change(Remote, Move, "aaa", "zzz")], big("zzz"), [Effect(Local, MoveLocal, "aaa", "zzz")]);
        yield return Folder("Folder.RenameToFirstCloud", big("zzz"), [Change(Remote, Move, "zzz", "aaa")], big("aaa"), [Effect(Local, MoveLocal, "zzz", "aaa")]);
        TreeEntry w = File("old/w", 8) with { Modified = Late }, gone2 = File("keep", 9);
        foreach (var side in new[] { Local, Remote }) {
            var tag = side == Local ? "Pc" : "Cloud";
            ExpectedEffect moved(string from, string to) => side == Local ? Effect(Remote, MoveRemote, from, to) : Effect(Local, MoveLocal, from, to);
            yield return Folder("Folder.FolderRecreated" + tag, tree, [Change(side, Delete, Old), Put(side, CreateFolder, Dir(Old)), Put(side, CreateFile, w)], [Dir(Old), w, gone2], []);
            yield return Folder("Folder.FolderToFile" + tag, tree, [Put(side, ReplaceFolderWithFile, File(Old, 5) with { Modified = Late })], [File(Old, 5) with { Modified = Late }, gone2], []);
            yield return Folder("Folder.MergeByHand" + tag, [.. tree, Dir("dir2")], [Change(side, Move, "old/a", "dir2/a"), Change(side, Delete, Old)], [Dir("dir2"), File("dir2/a", 1), gone2], [moved("old/a", "dir2/a")]);
            yield return Folder("Folder.MoveIntoFolder" + tag, [.. tree, Dir("dir2")], [Change(side, Move, Old, "dir2/old")], [Dir("dir2"), Dir("dir2/old"), File("dir2/old/a", 1), File("dir2/old/b", 2), Dir("dir2/old/sub"), File("dir2/old/sub/c", 3), gone2], [moved(Old, "dir2/old")]);
            yield return Folder("Folder.RenameThenReuse" + tag, tree, [Change(side, Move, Old, New), Put(side, CreateFolder, Dir(Old)), Put(side, CreateFile, w)], [.. atNew, Dir(Old), w], [moved("old/a", "new/a"), moved("old/b", "new/b"), moved("old/sub", "new/sub")]);
        }
        TreeEntry newEdit = File("new/a", 7, 7) with { Modified = Late };
        // The edit in Dropbox goes along with the folder and comes down at the new name.
        TreeEntry[] editedAtNew = [Dir(New), newEdit, File("new/b", 2), Dir("new/sub"), File("new/sub/c", 3), File("keep", 9)];
        ExpectedEffect[] whole = [Effect(Remote, MoveRemote, Old, New)];
        yield return Folder("Download.ParentRenamed", tree, [new DuringDownload(Change(Local, Move, Old, New)), Put(Remote, Edit, edited)], editedAtNew, whole, [Note(InfoFolderMovedEdited, New)]);
        yield return Folder("Download.ParentDeleted", tree, [new DuringDownload(Change(Local, Delete, Old)), Put(Remote, Edit, edited)], [Dir(Old), edited, File("keep", 9)], []) with { CheckNotices = false };
        yield return Folder("Folder.RenamePcEditCloud", tree, [Put(Remote, Edit, edited), Change(Local, Move, Old, New)], editedAtNew, whole, [Note(InfoFolderMovedEdited, New)]);
        yield return Folder("Folder.RenamePcThenEditPc", tree, [Change(Local, Move, Old, New), Put(Local, Edit, newEdit)], [Dir(New), newEdit, File("new/b", 2), Dir("new/sub"), File("new/sub/c", 3), File("keep", 9)], [Effect(Remote, MoveRemote, Old, New)]);
        yield return Folder("Folder.RenamePcThenDeleteChildPc", tree, [Change(Local, Move, Old, New), Change(Local, Delete, "new/b")], [Dir(New), File("new/a", 1), Dir("new/sub"), File("new/sub/c", 3), File("keep", 9)], [Effect(Remote, MoveRemote, Old, New)]);
        yield return Folder("Folder.RenamePcThenAddPc", tree, [Change(Local, Move, Old, New), Put(Local, CreateFile, File("new/extra", 8))], [.. atNew, File("new/extra", 8)], [Effect(Remote, MoveRemote, Old, New)]);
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

    private static CaseRow Row(string id, StartState start, CaseStep[] steps, TreeEntry[] pc,
        ExpectedNotice[]? notices = null, TreeEntry[]? remote = null, string[]? repairOnly = null,
        EndState state = EndState.Converged, string[]? basedUnread = null, ExpectedEffect[]? moves = null) => new(id, WorldKind.Single, start, steps,
        [new(A, state, pc, remote ?? pc, moves ?? [], notices ?? [], repairOnly ?? [], BasedWithoutNeedHash: basedUnread)]);

    private static CaseRow KindDiffers(string id, TreeEntry[] pc, TreeEntry[] remote, FirstRunPolicy policy = FirstRunPolicy.NewestWins) =>
        Row(id, Start(pc, remote, policy), [], policy == FirstRunPolicy.LocalWins ? pc : remote, policy == FirstRunPolicy.NewestWins ? [Note(InfoTieRemoteWon)] : null);

    // Settle identical trees first: real file IDs, revs and hashes become the baseline without a transfer.
    private static CaseRow FromBase(string id, TreeEntry[] baseline, CaseStep[] steps, TreeEntry[] pc,
        ExpectedNotice[]? notices = null, TreeEntry[]? remote = null,
        string[]? repairOnly = null, PairRules? rules = null, ExpectedEffect[]? moves = null) => Row(id, Start(baseline, baseline, rules: rules),
        steps, pc, notices, remote, repairOnly, moves: moves);

    // The runners give these rows a TurnSize.
    private static CaseRow Folder(string id, TreeEntry[] baseline, CaseStep[] steps, TreeEntry[] pc, ExpectedEffect[] moves, ExpectedNotice[]? notices = null) =>
        FromBase(id, baseline, steps, pc, notices, moves: moves);

    private static IEnumerable<CaseRow> Conflicts()
    {
        TreeEntry before = File(Item, 1) with { Modified = Early.AddSeconds(-1) }, pc = File(Item, 2), db = File(Item, 3), newer = db with { Modified = Late };
        TreeEntry folder = Dir(Item), child = File("item/child", 4);
        CaseStep[] tie = [Put(Local, Edit, pc), Put(Remote, Edit, db)];
        yield return FromBase("BothEdited.EqualTimes", [before], tie, [db], [Note(InfoTieRemoteWon)]);
        // The bin refuses the PC version once: it stays with its notice, and the ordinary retry then takes Dropbox's version.
        yield return FromBase("BothEdited.EqualTimes.BinRefused", [before], [new InjectFault(A, new("Recycle", 0, 1, Fakes.FaultKind.AccessDenied)),
            Put(Remote, Edit, db), Put(Local, Edit, pc), RepairSettled], [db], [Note(InfoTieRemoteWon)]);
        yield return FromBase("BothCreated.DropboxNewer", [], [Put(Local, CreateFile, pc), Put(Remote, CreateFile, newer)],
            [newer], [Note(InfoNewestRemoteWon)]);
        yield return FromBase("BothEdited.DropboxNewer", [before], [Put(Local, Edit, pc), Put(Remote, Edit, newer)],
            [newer], [Note(InfoNewestRemoteWon)]);
        StartState Synced(TreeEntry[] local, bool wasFolder)
        {
            var start = Start(local, [newer]);
            return start with { Pairs = [start.Pairs[0] with { FirstSyncDone = true,
                BaseRows = new Dictionary<string, BaseFacts> { [Item] = new(wasFolder, null, null, null, null, null, null, null, null) } }] };
        }
        yield return Row("FolderBecameFileOnBothSides", Synced([pc], true), [], [newer], [Note(InfoNewestRemoteWon)]);
        yield return Row("FileBecameFolderHereAndChangedInDropbox", Synced([folder, child], false), [], [newer], [Note(InfoTieRemoteWon)]);
        yield return Row("FirstSync.SameSizeAndSecond", Start([pc], [db]), [], [pc], remote: [db]);
        yield return Row("FirstSync.SameSecondOtherSize", Start([pc], [File(Item, 3, 4)]), [], [File(Item, 3, 4)], [Note(InfoTieRemoteWon)]);
        TreeEntry unreliable = pc with { Modified = DateTimeOffset.FromFileTime(0) };
        yield return Row("FirstSync.UntrustedTime", Start([unreliable], [newer]), [], [newer], [Note(InfoTieRemoteWon)]);
        TreeEntry laterFolder = folder with { Modified = Late };
        yield return Row("FirstSync.FileAgainstEmptyFolder", Start([pc], [folder]), [], [folder], [Note(InfoTieRemoteWon)]);
        yield return KindDiffers("FirstSync.FileAgainstFolderWithFile", [pc], [folder, child]);
        yield return KindDiffers("FirstSync.NewerFileAgainstFolderWithFile", [pc with { Modified = Late }], [folder, child]);
        yield return KindDiffers("FirstSync.NewerFileAgainstFolderWithEmptySubfolder", [pc with { Modified = Late }], [folder, Dir("item/sub")]);
        yield return KindDiffers("FirstSync.NewerFileAgainstFolderWithNestedFile", [pc with { Modified = Late }], [folder, Dir("item/sub"), File("item/sub/child", 4)]);
        yield return KindDiffers("FirstSync.NewerFolderAgainstFile", [laterFolder, child], [db]);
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
        yield return Row("FirstRun.NewestWins", Start([pc], [db]), [], [db], [Note(InfoNewestRemoteWon)]);
        yield return Row("FirstRun.LocalWins", Start([pc], [db], FirstRunPolicy.LocalWins), [], [pc]);
        TreeEntry laterPc = pc with { Modified = Late }, earlyDb = db with { Modified = Early };
        yield return Row("FirstRun.DropboxWins", Start([laterPc], [earlyDb], FirstRunPolicy.DropboxWins), [], [earlyDb]);
        yield return KindDiffers("FirstRun.LocalWins.FileAgainstFolder", [pc], [folder], FirstRunPolicy.LocalWins);
        yield return KindDiffers("FirstRun.DropboxWins.FileAgainstFolder", [pc], [folder], FirstRunPolicy.DropboxWins);
        yield return Row("FolderCapitals", Start([Dir("Folder")], [Dir("folder")]), [], [Dir("Folder")], remote: [Dir("folder")]);
        yield return Row("FirstSyncStampMatch", Start([pc], [pc]), [], [pc], basedUnread: [Item]);
        var matching = new DeletionRecord(true, Late, Hash(pc.Bytes!));
        StartState Deleted(TreeEntry[] local, DeletionRecord proof, string key = Item, PairRules? rules = null, TreeEntry[]? remote = null) =>
            Start(local, remote ?? [], deletions: new() { [key] = proof }, rules: rules);
        foreach (var (id, proof) in new[] {
            ("DeletedInDropbox.OtherContent", matching with { LastHash = Hash(db.Bytes!) }), ("DeletedInDropbox.BeforeLocalEdit", matching with { DeletedAt = Early.AddSeconds(-1) }),
            ("DeletedInDropbox.UnknownTime", matching with { DeletedAt = null }),
            ("DeletedInDropbox.UnknownContent", matching with { LastHash = null }), ("DeletedInDropbox.MalformedContentHash", matching with { LastHash = "invalid" }),
            ("DeletedInDropbox.NoDeletionRecord", matching with { IsDeleted = false }) })
            yield return Row(id, Deleted([pc], proof), [], [pc]);
        var uncertain = Deleted([pc], matching);
        yield return Row("DeletedInDropbox.WithinClockUncertainty", uncertain with { Pairs = [uncertain.Pairs[0] with { Clock = (TimeSpan.Zero, Late - Early) }] }, [], [pc]);
        var folderGone = new DeletionRecord(true, null, null);
        TreeEntry other = File("other", 4);
        foreach (bool isFolder in new[] { false, true })
        foreach (bool measured in new[] { false, true })
        {
            string kind = isFolder ? "Folder" : "File", clock = measured ? "Measured" : "Unmeasured";
            var start = Deleted([isFolder ? folder : pc, other], isFolder ? folderGone : matching, remote: [other]);
            if (!measured) start = start with { Pairs = [start.Pairs[0] with { Clock = null }] };
            bool removed = isFolder || measured;
            yield return Row($"FirstDeleted.{kind}.{clock}", start, [], removed ? [other] : [pc, other]);
        }
        yield return Row("DeletedInDropbox.FileInKeptFolder", Deleted([folder, child, other], matching with { LastHash = Hash(child.Bytes!) }, child.Path, remote: [folder]),
            [], [folder, other]);
        PairRules ignoredFile = new([], [new(IgnoreRule.KindName.FileName, "child")]);
        PairRules ignoredFolder = new([], [new(IgnoreRule.KindName.FolderName, "cache")]);
        yield return Row("DeletedInDropbox.EmptyFolder", Deleted([folder], folderGone), [], []);
        yield return Row("DeletedInDropbox.FolderWithIgnoredFile", Deleted([folder, child], folderGone, rules: ignoredFile), [], []);
        yield return Row("DeletedInDropbox.FolderWithIgnoredFolder", Deleted([folder, Dir("item/cache"), File("item/cache/x", 5)], folderGone, rules: ignoredFolder), [], []);
        TreeEntry sub = Dir("item/sub");
        yield return Row("DeletedInDropbox.NestedEmptyFolders", Start([folder, sub], [], deletions: new() { [Item] = folderGone, [sub.Path] = folderGone }), [], []);
        TreeEntry deep = File("item/sub/deep", 7);
        yield return Row("DeletedInDropbox.FolderWithDeletedFiles", Start([folder, child, sub, deep], [], deletions: new() {
            [Item] = folderGone, [child.Path] = matching with { LastHash = Hash(child.Bytes!) }, [sub.Path] = folderGone, [deep.Path] = matching with { LastHash = Hash(deep.Bytes!) } }), [], []);
        yield return Row("DeletedInDropbox.FolderWithUndeletedSubfolder", Deleted([folder, sub], folderGone), [], [folder, sub]);
        yield return Row("DeletedInDropbox.FolderWithFile", Deleted([folder, child], folderGone), [], [folder, child]);
        yield return Row("DeletedInDropbox.FolderWithExcludedFile", Deleted([folder, child], folderGone, rules: new([new(child.Path)], [])), [], [folder, child], [Note(InfoFolderKept)], [folder]);
        TreeEntry link = Dir("item/link") with { Access = EntryAccess.ReparseLink, LinkTarget = "outside" };
        yield return Row("DeletedInDropbox.FolderWithLink", Deleted([folder, link], folderGone), [],
            [folder, link], [Note(InfoFolderKept), Note(FailSkipped, "item/link")], [folder], state: EndState.Failing);
        TreeEntry adjacent = Dir("item!"), survivor = File("item!/x", 6);
        yield return Row("DeletedInDropbox.SiblingSortedInsideFolder", Deleted([folder, child, adjacent, survivor], folderGone, rules: ignoredFile), [], [adjacent, survivor]);
    }

    private static IEnumerable<CaseRow> Moves()
    {
        TreeEntry file = File(Old, 1), moved = file with { Path = New };
        TreeEntry edited = File(Old, 2) with { Modified = Late }, movedEdit = edited with { Path = New };
        TreeEntry folder = Dir(Old), child = File("old/child", 3), newFolder = Dir(New), newChild = child with { Path = "new/child" };
        TreeEntry[] single = [file], tree = [folder, child], atNew = [newFolder, newChild];
        Stimulus move = Change(Local, Move, Old, New), rmove = Change(Remote, Move, Old, New);
        Stimulus dropChild = Change(Remote, Delete, child.Path), caseMove = Change(Local, RenameCase, Old, "OLD");
        ExpectedNotice moveEdited = Note(InfoMoveEdited, New);
        // The one move each row makes on the other side; a row without one splits into copies and removals, or finds the move already made.
        ExpectedEffect[] followed = [Effect(Remote, MoveRemote, Old, New)], taken = [Effect(Local, MoveLocal, Old, New)],
            childFollowed = [Effect(Remote, MoveRemote, child.Path, newChild.Path)], capitals = [Effect(Remote, RenameCaseRemote, Old, "OLD")];
        yield return FromBase("MoveOnly", single, [move], [moved], moves: followed);
        yield return FromBase("MoveAndEdit", single, [move, Put(Local, Edit, movedEdit)], [movedEdit], moves: followed);
        yield return FromBase("MoveAndDelete", single, [move, Change(Remote, Delete, Old)], [moved], [Note(InfoMoveDeleted, New)]);
        yield return FromBase("MoveAndEditOpposite", single, [move, Put(Remote, Edit, edited)], [moved, edited], [moveEdited]);
        // Both users move the baseline file before either move propagates. Settle advances the fake clock only after the local move.
        yield return FromBase("DifferentDestinations", single, [Change(Remote, Move, Old, "right"), Change(Local, Move, Old, "left")],
            [file with { Path = "left" }, file with { Path = "right" }], [Note(InfoMovedTwice, "left")])
            with { ContinuationLatency = TimeSpan.FromMilliseconds(1) };
        TreeEntry caps = file with { Path = "OLD" }, title = file with { Path = "Old" };
        yield return FromBase("Capitals", single, [caseMove], [caps], moves: capitals);
        var diverged = Start([caps], [title]);
        var baseline = new BaseFacts(false, null, file.Bytes!.LongLength, file.Modified!.Value.UtcTicks, null, null, Hash(file.Bytes), file.Bytes.LongLength, file.Modified.Value.ToUnixTimeSeconds());
        yield return Row("DifferentCapitals", diverged with { Pairs = [diverged.Pairs[0] with { FirstSyncDone = true, BaseRows = new Dictionary<string, BaseFacts> { [Old] = baseline } }] }, [], [caps], [Note(InfoCapitalsDiffer, Old)], [title]);
        yield return FromBase("CapitalsRenamedInDropbox", single, [Change(Remote, RenameCase, Old, caps.Path), RepairSettled], [caps], repairOnly: [Old], moves: [Effect(Local, RenameCaseLocal, Old, caps.Path)]);
        yield return FromBase("MoveWithoutTransfer", single, [rmove], [moved], moves: taken);
        yield return FromBase("FolderMovedAndMovedBack", tree, [move with { Settle = true }, Change(Remote, Move, New, Old)], tree, moves: [.. followed, Effect(Local, MoveLocal, New, Old)]);
        yield return FromBase("FolderMovedInDropbox", tree, [rmove], atNew, moves: taken);
        foreach (string id in new[] { "ChildMovedOutThenFolderDeleted", "ChildMovedOutThenFolderDeleted.Repair" })
        {
            CaseStep[] steps = [Change(Local, Move, child.Path, New), Change(Local, Delete, Old)];
            yield return FromBase(id, tree, id == "ChildMovedOutThenFolderDeleted.Repair" ? [.. steps, RepairSettled] : steps,
                [child with { Path = New }], moves: [Effect(Remote, MoveRemote, child.Path, New)]);
        }
        yield return FromBase("FolderMovedOutThenParentDeleted", [Dir("gone"), Dir("gone/old"), child with { Path = "gone/old/child" }],
            [Change(Local, Move, "gone/old", New), Change(Local, Delete, "gone")], atNew, moves: [Effect(Remote, MoveRemote, "gone/old", New)]);
        yield return FromBase("FolderMovedOnPc", tree, [move], atNew, moves: followed);
        yield return FromBase("FolderMovedOnPc.Repair", tree, [move, RepairSettled], atNew, moves: followed);
        // Dropbox never names the deleted child at its new place, so the PC keeps it until a Repair compares both sides.
        yield return FromBase("Folder.RenamePcChildDeletedMeanwhile", tree, [new BeforeRemoteMove(A, child.Path), move, RepairSettled], [newFolder], repairOnly: [newChild.Path], moves: followed);
        TreeEntry upperFolder = Dir("OLD"), upperChild = child with { Path = "OLD/child" };
        yield return FromBase("FolderCapitalsRenamed", tree, [caseMove], [upperFolder, upperChild], moves: capitals);
        yield return FromBase("FolderCapitalsRenamed.ChildDeletedInDropbox", tree, [caseMove, dropChild], [upperFolder], moves: capitals);
        // Another device changes only the capitals: in Dropbox the item passes through a temporary name. This device reads that name in one turn and
        // the last one in the next, or both before a turn. It follows, by the item's Dropbox number, and renames nothing in Dropbox.
        // A refused rename leaves no effect to compare, so the answer to the first move this device sends there is lost, and a move without an answer is
        // not listed. That first one must be the witness, which the user moves here at the end: after any earlier try the witness is listed, and the row fails.
        TreeEntry witness = File("witness", 5), witnessMoved = witness with { Path = "witness moved" };
        CaseStep[] NothingSentBefore(params CaseStep[] renames) => [new InjectFault(A, new(nameof(IRemoteWriter.MoveAsync), 0, 1, Fakes.FaultKind.LostAfterWrite)),
            .. renames, Change(Local, Move, witness.Path, witnessMoved.Path)];
        string Between(string name) => PathNames.CaseRenamePath(name, SettingsParser.Load().CaseRenameSuffix);
        Stimulus Settled(string from, string to) => Change(Remote, Move, from, to) with { Settle = true };
        const string accented = "caf\u00e9", accentedCapitals = "CAF\u00c9";
        foreach (var (id, name, capital, before, after) in new (string, string, string, TreeEntry[], TreeEntry[])[] {
                     ("CapitalsChangedElsewhere", Old, caps.Path, single, [caps]),
                     ("CapitalsChangedElsewhere.Folder", Old, caps.Path, tree, [upperFolder, upperChild]),
                     ("CapitalsChangedElsewhere.Accent", accented, accentedCapitals, [file with { Path = accented }], [file with { Path = accentedCapitals }]) })
        {
            var between = Between(name);
            TreeEntry[] start = [.. before, witness], end = [.. after, witnessMoved];
            yield return FromBase(id + ".TurnBetween", start, NothingSentBefore(Settled(name, between), Settled(between, capital)), end,
                moves: [Effect(Local, MoveLocal, name, between), Effect(Local, MoveLocal, between, capital)]);
            // The pages wait for the clock, which runs only once both renames are made.
            yield return FromBase(id + ".OneTurn", start, NothingSentBefore(Change(Remote, Move, name, between), Settled(between, capital)), end, moves: [Effect(Local, RenameCaseLocal, name, capital)])
                with { ContinuationLatency = TimeSpan.FromMilliseconds(1) };
        }
        // The disk holds the accent as a letter and a mark, Dropbox as one letter: one name. No rule says how the disk
        // writes the new capitals, so a last rename to a plain name leaves only what is certain: one item, its content, and nothing renamed in Dropbox.
        var accentedBetween = Between(accented);
        yield return Row("CapitalsChangedElsewhere.AccentAsMark", Start([file with { Path = "cafe\u0301" }, witness], [file with { Path = accented }, witness]),
            NothingSentBefore(Settled(accented, accentedBetween), Settled(accentedBetween, accentedCapitals), Settled(accentedCapitals, New)), [moved, witnessMoved],
            moves: [Effect(Local, MoveLocal, accented, accentedBetween), Effect(Local, MoveLocal, accentedBetween, accentedCapitals), Effect(Local, MoveLocal, accentedCapitals, New)]);
        yield return FromBase("FolderMovedTwiceOnPc", tree, [Change(Local, Move, Old, "middle"), Change(Local, Move, "middle", New)], atNew, moves: followed);
        TreeEntry replacement = File(child.Path, 4) with { Modified = Late };
        yield return FromBase("FolderMoved.ChildReplacedInDropbox", tree, [move, dropChild, Put(Remote, CreateFile, replacement)],
            [.. atNew, folder, replacement]);
        TreeEntry changedChild = File(newChild.Path, 5) with { Modified = Late };
        yield return FromBase("FolderMoved.ChildEditedAndDeletedInDropbox", tree, [move, Put(Local, Edit, changedChild), dropChild], [newFolder, changedChild]);
        TreeEntry keep = File("unrelated", 7), occupant = File("new/other", 8);
        CaseStep[] merge = [Put(Remote, CreateFolder, newFolder), Put(Remote, CreateFile, occupant), move];
        yield return FromBase("MoveIntoOccupiedFolder", tree, merge, [.. atNew, occupant], moves: childFollowed);
        yield return FromBase("MoveIntoOccupiedFolder.WithUnrelatedFile", [.. tree, keep], merge, [.. atNew, occupant, keep], moves: childFollowed);
        // The excluded PC file goes with its folder; Dropbox keeps the other file that already has the new name.
        TreeEntry namesake = newChild with { Bytes = [9] };
        yield return Row("MoveIntoOccupiedFolder.ChildExcluded", Start(tree, [folder], rules: new([new(child.Path)], [])),
            [Put(Remote, CreateFolder, newFolder), Put(Remote, CreateFile, namesake), move], atNew, remote: [newFolder, namesake]);
        yield return FromBase("SameFolderMoveOnBothSides", tree, [move, rmove, RepairSettled], atNew);
        yield return FromBase("OccupiedDestination.File", single, [Put(Remote, CreateFile, moved), move], [moved]);
        yield return FromBase("HardLinkedFile.CapitalsRenamed", single, [Change(Local, HardLink, Old, "alias") with { Settle = true }, caseMove],
            [caps, file with { Path = "alias" }], moves: capitals);
        yield return FromBase("FolderMoved.ChildHardLinkedInPair", tree, [Change(Local, HardLink, child.Path, "alias") with { Settle = true }, move],
            [.. atNew, child with { Path = "alias" }], moves: followed);
        yield return FromBase("FolderMoved.ChildHardLinkedToExcluded", tree, [Change(Local, HardLink, child.Path, "outside") with { Settle = true }, move],
            [.. atNew, child with { Path = "outside" }], remote: atNew, rules: new([new("outside")], []), moves: followed);
        yield return FromBase("FolderMoved.TooManyFilesForOneMove", tree, [new InjectFault(A, new(nameof(IRemoteWriter.MoveAsync), 0, 1, Fakes.FaultKind.TooManyFiles)), move], atNew, moves: childFollowed);
        yield return FromBase("FolderMoved.ChildDeletedInDropbox", tree, [move, dropChild], atNew);
        yield return FromBase("FolderMoved.ChildDeletedInDropbox.Repair", tree, [move, dropChild, RepairSettled], atNew, [Note(InfoMoveDeleted, newChild.Path)]);
        yield return FromBase("FolderReplacedByRemoteFile", tree, [Put(Remote, ReplaceFolderWithFile, edited)], [edited]);
        yield return FromBase("FileReplacedByPcFolder", single, [Put(Local, ReplaceFileWithFolder, folder), Put(Local, CreateFile, child)], tree);
    }
}
