using System.Text;
using SyncShark.Cases.Tests.Fakes;
using static SyncShark.Cases.Tests.Convergence.StimulusKind;
using static SyncShark.Core.Contracts.Side;
using static SyncShark.Core.Contracts.TextKey;

namespace SyncShark.Cases.Tests.Convergence;

/// <summary>Rows for folders, exclusions, recovery, churn and overlapping pairs.</summary>
public static class CasesB
{
    /// <summary>Every row of this class.</summary>
    public static IEnumerable<CaseRow> Rows => CutRenames().Concat(Folders()).Concat(Scope()).Concat(Recovery()).Concat(Returned()).Concat(Churn()).Concat(Overlap()).Concat(Risks()).Concat(Guarded()).Concat(RecoveryEvents()).Concat(WorldEvents());

    private const string A = "A", B = "B", D = "folder", C = "folder/child", F = "folder/free", I = "item";
    private static readonly DateTimeOffset Epoch = DateTimeOffset.UnixEpoch;
    private static TreeEntry File(string path, string content) => new(path, Encoding.UTF8.GetBytes(content), Epoch);
    private static readonly TreeEntry LinkTarget = Dir("target");
    private static TreeEntry Link(string path) => new(path, null, Access: EntryAccess.ReparseLink, LinkTarget: LinkTarget.Path);
    private static TreeEntry Dir(string path) => new(path, null);
    private static readonly TreeEntry Folder = Dir(D), Child = File(C, "original child"), Free = File(F, "free sibling"),
        Old = File(I, "before"), New = File(I, "edited bytes"), Replacement = File(D, "replacement file"), EditedChild = File(C, "changed child bytes");
    private static TreeEntry[] Tree => [Folder, Child, Free];
    private static PairStart Pair(string id, TreeEntry[] remote, PairRules? rules = null) =>
        new(id, remote, null, new Dictionary<string, DeletionRecord>(), FirstSyncDone: true, Rules: rules);
    private static StartState Start(TreeEntry[] pc, TreeEntry[]? remote = null, PairRules? rules = null) =>
        new(pc, [Pair(A, remote ?? pc, rules)]);
    private static Stimulus S(Side side, StimulusKind op, string path = "", string? target = null, byte[]? bytes = null, bool settle = false, string pair = A) =>
        new(pair, side, op, path, target, bytes, Settle: settle);
    private static Stimulus Write(Side side, StimulusKind op, TreeEntry e, bool settle = false, string pair = A) => new(pair, side, op, e.Path, Bytes: e.Bytes, Modified: e.Modified, Settle: settle);
    private static ExpectedNotice N(string path, TextKey key) => new(path, key);
    private static ExpectedPair End(TreeEntry[] pc, TreeEntry[]? remote = null, ExpectedNotice[]? notes = null,
        EndState state = EndState.Converged, string pair = A, TextKey? error = null, ExpectedEffect[]? moves = null) => new(pair, state, pc, remote ?? pc, moves ?? [], notes ?? [], [], error);
    private static ExpectedEffect Followed(string from, string to) => new(Remote, Op.MoveRemote, from, to);
    private static CaseRow Row(string id, StartState start, CaseStep[] steps, ExpectedPair end) => new(id, WorldKind.Single, start, steps, [end]);
    private static PairRules Exclude(Side side, string path) => new([new(path, side == Local ? Kept.Local : Kept.Remote)], []);
    private static InjectFault Fault(string call, FaultKind kind) => new(A, new(call, 0, 1, kind));
    /// <summary>The change is made in Dropbox when the PC sends its next file and Dropbox has not taken it yet.</summary>
    internal static InjectFault BeforeUpload(Stimulus change) => new(change.Pair, new(nameof(IRemoteWriter.UploadAsync), 0, 1, FaultKind.EditedOnTheWay), OnFire: change);
    private static Restart Clean() => new(A, RestartKind.Clean, Settle: true);

    private static IEnumerable<CaseRow> CutRenames()
    {
        var suffix = SettingsParser.Load().CaseRenameSuffix;
        var fault = new Fault(nameof(IRemoteWriter.MoveAsync), 0, 1, FaultKind.LostAfterWrite);
        var rename = S(Local, RenameCase, D, D.ToUpperInvariant());
        var restart = new Restart(A, RestartKind.CrashAfterMember, fault, InterruptedRename: rename);
        var sub = Dir("folder/sub");
        TreeEntry[] lower = [Folder, Child, sub];
        TreeEntry[] Spelled(string name) => [.. lower.Select(e => e with { Path = name + e.Path[D.Length..] })];
        var upper = Spelled("FOLDER");
        var start = Start(lower);
        ExpectedEffect Rename(string name) => new(Remote, Op.RenameCaseRemote, PathNames.CaseRenamePath(D, suffix), name);
        var done = Rename(upper[0].Path);
        var plain = End(upper, moves: [done]);
        CaseRow Cut(string id, Restart stop, ExpectedPair end, StartState? setup = null) =>
            Row("CutRename." + id, setup ?? start, [new InjectFault(A, fault), rename, stop], end with { EveryEffect = true });
        yield return Cut("Folder", restart, plain);
        var edited = EditedChild with { Path = upper[1].Path, Modified = Epoch.AddDays(1) };
        yield return Cut("Edited", restart with { WhileClosed = Write(Local, Edit, edited) },
            End([upper[0], edited, upper[2]], moves: [done, new(Remote, Op.Upload, C)]));
        var added = Free with { Path = "FOLDER/free" };
        yield return Cut("Added", restart with { WhileClosed = Write(Local, CreateFile, added) },
            End([.. upper, added], moves: [done, new(Remote, Op.Upload, added.Path)]));
        var behind = restart with { FeedBehind = true, WhileClosed = Write(Local, CreateFile, added) };
        var uploaded = new ExpectedEffect(Remote, Op.Upload, added.Path);
        yield return Cut("Held", behind, End([.. upper, added], moves: [done, uploaded]));
        yield return Cut("Refused", behind with { RefusedName = true }, End([.. upper, added], moves: [done, uploaded]));
        yield return Row("FolderCapitalsRenamed.Held", start, [behind with { Kind = RestartKind.Clean, AtMember = null }],
            End([.. upper, added], moves: [uploaded, new(Remote, Op.RenameCaseRemote, D, upper[0].Path)]) with { EveryEffect = true });
        yield return Cut("DeletedChild", restart with { WhileClosed = S(Local, Delete, upper[1].Path) },
            End([upper[0], upper[2]], moves: [done, new(Remote, Op.DeleteRemote, C)]));
        const string third = "Folder";
        yield return Cut("Spelling." + third, restart with { WhileClosed = S(Local, RenameCase, upper[0].Path, third) },
            End(Spelled(third), moves: [Rename(third)]));
        var kept = File("folder/sub/kept", "only in Dropbox");
        var excluded = Start([Folder, Child], [.. lower, kept], Exclude(Remote, sub.Path));
        foreach (var one in new[] { true, false })
            yield return Cut(one ? "Excluded.OnePage" : "Excluded.Split", restart with { OnePage = one },
                End(upper[..2], [.. upper, kept with { Path = "FOLDER/sub/kept" }], moves: [done]), excluded);
        yield return Cut("Paused", restart with { Paused = true }, plain);
        yield return Cut("Walk", restart with { Walk = true }, plain);
    }

    private static IEnumerable<CaseRow> Folders()
    {
        var deleted = S(Remote, Delete, D, settle: true);
        yield return Row("FolderDeletedInDropbox.Plain", Start(Tree), [deleted], End([]));
        yield return Row("FolderDeletedInDropbox.StaleExclusion", Start([Folder], rules: Exclude(Local, C)), [deleted], End([]));
        yield return Row("FolderDeletedInDropbox.IgnoredChild", Start(Tree, [Folder, Free], rules: new([], IgnoreRule.Parse("FileName:child"))),
            [deleted], End([]));
        yield return Row("FolderDeletedInDropbox.ExcludedChild", Start(Tree, [Folder, Free], rules: Exclude(Local, C)), [deleted],
            End([Folder, Child], [Folder], [N(D, InfoFolderKept)]));
        var sub = Dir("folder/b"); var keep = File("folder/b/excluded", "keep"); var other = File("folder/b/other", "nested sibling");
        yield return Row("FolderDeletedOnPc.ExcludedGrandchild", Start([Folder, sub, Free, other], [Folder, sub, Free, other, keep], Exclude(Remote, keep.Path)),
            [S(Local, Delete, D, settle: true)], End([Folder, sub], [Folder, sub, keep], [N(D, InfoFolderKept), N(sub.Path, InfoFolderKept)])) with { TurnSize = Tree.Length };
        yield return Row("FolderDeletedOnPc.StaleExclusion", Start([Folder, sub, Free, other], rules: Exclude(Remote, keep.Path)),
            [S(Local, Delete, D, settle: true)], End([])) with { TurnSize = Tree.Length };
        foreach (var (id, op) in new[] { ("FolderDeletedInDropbox.EditedChild", Edit), ("FolderDeletedInDropbox.SafeSavedChild", SafeSave) })
        {
            var saved = Write(Local, op, EditedChild, settle: true);
            yield return Row(id + ".DeletionFirst", Start(Tree), [BeforeUpload(deleted), saved], End([Folder, EditedChild]));
            yield return Row(id + ".UploadFirst", Start(Tree), [saved, deleted], End([]));
        }
        foreach (var side in new[] { Local, Remote })
        {
            yield return Row("FolderCreated.Empty" + side, Start([]), [S(side, CreateFolder, D, settle: true)], End([Folder]));
            yield return Row("FolderCreated.WithFile" + side, Start([]), [S(side, CreateFolder, D), Write(side, CreateFile, Child, true)], End([Folder, Child]));
        }
        // An outer-pair move crosses the inner root in a single rename, without separate child-create events.
        var root = Dir("Child"); var incoming = Dir("incoming"); var inside = Child with { Path = "incoming/child" };
        TreeEntry[] original = [root, incoming, inside];
        yield return Two("InnerPair.FolderMovedIn", WorldKind.Nested, original, Pair(A, original), Pair(B, []),
            [S(Local, Move, "incoming", "Child/folder", settle: true)], End([root, Dir("Child/folder"), inside with { Path = "Child/folder/child" }], moves: [Followed("incoming", "Child/folder")]),
            End([Folder, Child], pair: B));
        yield return Row("FileAddedToFolder", Start([Folder, Free]), [Write(Local, CreateFile, Child, true)], End(Tree));
        yield return Row("FileReplacedByFolderInDropbox", Start([Replacement]), [S(Remote, ReplaceFileWithFolder, D), Write(Remote, CreateFile, Child, true)],
            End([Folder, Child]));
        foreach (var (id, side) in new[] { ("FolderReplacedByFile.OnPc", Local), ("FolderReplacedByFile.InDropbox", Remote) })
            yield return Row(id, Start(Tree), [Write(side, ReplaceFolderWithFile, Replacement, true)], End([Replacement]));
        foreach (var side in new[] { Local, Remote })
        {
            bool pc = side == Local;
            yield return Row("FolderReplacedByFile.ExcludedChild" + (pc ? "Pc" : "Cloud"), Start([Folder, Child], rules: Exclude(side, C)),
                [Write(pc ? Remote : Local, ReplaceFolderWithFile, Replacement, true)], End(pc ? [Folder, Child] : [Replacement],
                    pc ? [Replacement] : [Folder, Child], [N(D, FailKindDiffers)], EndState.Failing));
        }
        // Only what is left out, its folder and the file from Dropbox wait; what was synced beside it goes to the bin.
        var replaced = Write(Remote, ReplaceFolderWithFile, Replacement, true); var gone = S(Local, Delete, C);
        foreach (var (id, beside) in new[] { ("CleanFile", new[] { Free }), ("CleanSubfolder", new[] { sub, other }) })
            yield return Row("FolderReplacedByFile.BesideExcluded." + id, Start([Folder, Child, .. beside], rules: Exclude(Local, C)), [replaced],
                End([Folder, Child], [Replacement], [N(D, FailKindDiffers)], EndState.Failing));
        yield return Row("FolderReplacedByFile.BesideExcluded.ExcludedGone", Start(Tree, rules: Exclude(Local, C)), [gone, replaced], End([Replacement]));
        yield return Row("FolderReplacedByFile.BesideExcluded.BinRefusedOnce", Start(Tree, rules: Exclude(Local, C)),
            [gone, Fault("Recycle", FaultKind.AccessDenied), S(Remote, Delete, F), replaced], End([Replacement]));
        yield return Row("FileAgainstFolder.NoRecord", Start([Folder], [Replacement]), [S(Local, Repair, settle: true)],
            End([Replacement], notes: [N(D, InfoTieRemoteWon)]));
        yield return Row("FolderWithFilesAgainstFile.NoRecord", Start([.. Tree, Dir("folder/sub"), File("folder/sub/inner", "nested file")], [Replacement]), [S(Local, Repair, settle: true)],
            End([Replacement], notes: [N(D, InfoTieRemoteWon)]));
        var a = File(I, "before"); var b = File(I, "after!");
        yield return Row("FileDeletedInDropbox.EditedWithSameSizeAndTime", Start([a]), [Write(Local, EditKeepingSizeAndTime, b), S(Remote, Delete, I, settle: true)], End([b]));
    }

    private static IEnumerable<CaseRow> Scope()
    {
        foreach (var (id, rule, path) in new[] { ("Ignored.File", "FileName:item", I), ("Ignored.NamePrefix", "FileNamePrefix:~$", "~$draft"),
                     ("Ignored.Extension", "FileExtension:.tmp", "report.tmp"), ("Ignored.FileName", "FileName:note", "note"), ("Ignored.FolderName", "FolderName:cache", "cache/item") })
        {
            TreeEntry[] pc = path.Contains('/') ? [Dir("cache"), File(path, "local ignored")] : [File(path, "local ignored")];
            TreeEntry[] remote = path.Contains('/') ? [Dir("cache"), File(path, "remote ignored")] : [File(path, "remote ignored")];
            yield return Row(id, Start(pc, remote, rules: new([], IgnoreRule.Parse(rule))), [S(Local, Repair, settle: true)], End(pc, remote));
        }
        yield return Row("FileMovedIntoExcludedFolder", Start([Old, Folder], [Old], rules: Exclude(Local, D)), [S(Local, Move, I, C, settle: true)],
            End([Folder, Old with { Path = C }], []));
        yield return Row("FileCreatedAfterExclusion", Start([]), [S(Local, AddExclusion, I), Write(Local, CreateFile, Old, true)], End([Old], []));
        yield return Row("IgnoreRuleSetThenCleared", Start([]), [S(Local, SetIgnores, "FileName:item"), Write(Remote, CreateFile, Old, true),
            S(Local, SetIgnores, "none", settle: true)], End([Old]));
        // A name with an invisible character is a name like any other, and not the name it looks like.
        foreach (var side in new[] { Local, Remote })
        {
            var blank = Dir("\u0085"); var plain = File("ab", "same look"); var unseen = plain with { Path = "a\u200Bb" }; var inside = unseen with { Path = blank.Path + "/" + unseen.Path };
            yield return Row("InvisibleName.Created" + side, Start([]), [S(side, CreateFolder, blank.Path), Write(side, CreateFile, inside, true)], End([blank, inside]));
            yield return Row("InvisibleName.BesideLookalike" + side, Start([plain]), [Write(side, CreateFile, unseen, true)], End([plain, unseen]));
            yield return Row("InvisibleName.Renamed" + side, Start([plain]), [S(side, Move, plain.Path, unseen.Path, settle: true)],
                End([unseen], moves: [side == Local ? Followed(plain.Path, unseen.Path) : new ExpectedEffect(Local, Op.MoveLocal, plain.Path, unseen.Path)]));
        }
        var invalid = File("CON.txt", "only on provider");
        yield return Row("NameWindowsRefuses", Start([], [invalid]), [S(Local, Repair, settle: true)], End([], [invalid], [N(invalid.Path, FailNameForbidden)], EndState.Failing));
        var skippedLink = End([LinkTarget, Link(I)], [LinkTarget], [N(I, FailSkipped)], EndState.Failing);
        yield return Row("LinkCreated.Junction", Start([LinkTarget]), [new CreateJunction(A, I, LinkTarget.Path, true)], skippedLink);
        yield return Row("LinkCreated.SymbolicLink", Start([LinkTarget]), [S(Local, CreateReparseLink, I, LinkTarget.Path, settle: true)], skippedLink);
        yield return Row("PlaceholderCreated", Start([]), [S(Local, CreatePlaceholder, I, settle: true)],
            End([new(I, [], Access: EntryAccess.Placeholder)], [], [N(I, FailSkipped)], EndState.Failing));
    }

    private static IEnumerable<CaseRow> Recovery()
    {
        InjectFault OlderUploadRace(string path, StimulusKind op) => new(A, new(nameof(IRemoteWriter.UploadAsync), 0, 1, FaultKind.Changed),
            OnFire: Write(Remote, op, File(path, "racing bytes") with { Modified = Epoch.AddDays(-1) }));
        foreach (var (id, call, kind, side) in new[] { ("FolderReplacedByFile.DownloadInterrupted", nameof(IRemoteReader.DownloadAsync), FaultKind.LostBeforeWrite, Remote),
                     ("FolderReplacedByFile.SourceUnreadable", "OpenRead", FaultKind.AccessDenied, Local),
                     ("FolderReplacedByFile.UploadLost", nameof(IRemoteWriter.UploadAsync), FaultKind.LostBeforeWrite, Local) })
            yield return Row(id, Start(Tree), [Fault(call, kind), Write(side, ReplaceFolderWithFile, Replacement), S(Local, Repair, settle: true)],
                End([Replacement]));
        yield return Row("FolderReplacedByFile.DropboxFileAppeared", Start(Tree), [OlderUploadRace(D, CreateFile), Write(Local, ReplaceFolderWithFile, Replacement), S(Local, Repair, settle: true)],
            End([Replacement], notes: [N(D, InfoNewestPcWon)]));
        foreach (var call in new[] { "Recycle", "OpenRead" })
            yield return Row("RemovalRefused." + call, Start([Old]), [Fault(call, FaultKind.AccessDenied), S(Remote, Delete, I), S(Local, Repair, settle: true)], End([]));
        yield return Row("UploadRefused.EditedInDropbox", Start([Old]), [OlderUploadRace(I, Edit), Write(Local, Edit, New, true)], End([New], notes: [N(I, InfoNewestPcWon)]));
        var moved = Old with { Path = "moved" }; var moveFault = new Fault(nameof(IRemoteWriter.MoveAsync), 0, 1, FaultKind.LostAfterWrite);
        yield return Row("CrashAfterMove", Start([Old]), [new InjectFault(A, moveFault), S(Local, Move, I, moved.Path),
            new Restart(A, RestartKind.CrashAfterMember, moveFault, true)], End([moved]));
        // Loop recovery after re-inclusion of a Not synced folder whose clean base is the Dropbox copy: newest wins picks Dropbox over the older PC edit;
        // dying between recycling the PC edit and installing Dropbox's copy must not read as a PC delete of a synced file.
        var notSyncedEdit = File(C, "edited while not synced") with { Modified = Epoch.AddDays(-1) };
        yield return Row("SyncAgain.KillAfterRecycle", Start(Tree), [S(Local, AddExclusion, D, settle: true), Write(Local, Edit, notSyncedEdit, true),
            new KillAfterRecycle(A, C), S(Local, RemoveExclusion, D), Clean()], End(Tree));
        // The same Sync again whose download fails because the user deleted the PC file meanwhile: the scan had found two versions, so the deletion of one
        // says nothing about the other, and the retry brings Dropbox's version.
        yield return Row("SyncAgain.DeleteDuringDownload", Start(Tree), [S(Local, AddExclusion, D, settle: true), Write(Local, Edit, notSyncedEdit, true),
            new DuringDownload(S(Local, Delete, C)), S(Local, RemoveExclusion, D, settle: true)], End(Tree));
        // Sync again of a folder that the ignore rules hide waits: nothing in it changes until the rule goes, and then the first-sync choice still decides.
        var later = File(C, "edited in Dropbox meanwhile") with { Modified = Epoch.AddDays(1) };
        CaseStep[] hidden = [S(Local, AddExclusion, D, settle: true), Write(Remote, Edit, later, true), S(Local, SetIgnores, "FolderName:" + D),
            S(Local, RemoveExclusion, D, settle: true)];
        yield return Row("SyncAgain.FolderIgnored", Start(Tree), hidden, End(Tree, [Folder, later, Free]));
        yield return Row("SyncAgain.FolderNoLongerIgnored", Start(Tree), [.. hidden, S(Local, SetIgnores, "none", settle: true)],
            End([Folder, later, Free], notes: [N(C, InfoNewestRemoteWon)]));
        yield return Row("Restart.AfterFolderMove", Start([Folder, Child]), [S(Local, Move, D, "moved"), Clean()],
            End([Dir("moved"), Child with { Path = "moved/child" }], moves: [Followed(D, "moved")]));
        yield return Row("Restart.AfterFolderCreatedInDropbox", Start([]), [S(Remote, CreateFolder, D), Write(Remote, CreateFile, Child), Clean()],
            End([Folder, Child]));
        yield return Row("Restart.DuringRepair", Start([Old]), [Write(Local, Edit, New), S(Local, Repair), Clean()], End([New]));
        yield return Row("DropboxCursorReset", Start([Old]), [Fault(nameof(IRemoteReader.ContinueAsync), FaultKind.CursorReset), Write(Remote, Edit, New, true)], End([New]));
        yield return Row("LocalCursorLost", Start([Old]), [Write(Remote, Edit, New), new Restart(A, RestartKind.LoseCursor, Settle: true)], End([New]));
        yield return Row("RateLimited.Read", Start([Old]), [Fault(nameof(IRemoteReader.ContinueAsync), FaultKind.RateLimited), Write(Remote, Edit, New, true)], End([New]));
        yield return Row("ListingInterrupted", Start(Tree), [new InjectFault(A, new(nameof(IRemoteReader.ListAsync), 1, 1, FaultKind.ListingFailed)),
            Write(Local, Edit, EditedChild), S(Local, Repair, settle: true)], End([Folder, EditedChild, Free]));
        foreach (var (id, call, kind) in new[] { ("RateLimited.Upload", nameof(IRemoteWriter.UploadAsync), FaultKind.RateLimited),
                     ("NamespaceBusy.Upload", nameof(IRemoteWriter.UploadAsync), FaultKind.NamespaceBusy), ("UploadLost", nameof(IRemoteWriter.UploadAsync), FaultKind.LostBeforeWrite) })
            yield return Row(id, Start([Old]), [Fault(call, kind), Write(Local, Edit, New), S(Local, Repair, settle: true)], End([New]));
        yield return Row("UploadRefused.EditedInDropboxThenRepair", Start([Old]), [OlderUploadRace(I, Edit), Write(Local, Edit, New), S(Local, Repair, settle: true)],
            End([New], notes: [N(I, InfoNewestPcWon)]));
        // The lost rename stopped at its temporary name; the rename that is logged is the one that finishes it from there.
        ExpectedEffect finished = new(Remote, Op.RenameCaseRemote, PathNames.CaseRenamePath(I, SettingsParser.Load().CaseRenameSuffix), "ITEM");
        var fileRename = S(Local, RenameCase, I, "ITEM");
        yield return Row("CutRename.File", Start([Old]), [new InjectFault(A, moveFault), fileRename,
            new Restart(A, RestartKind.CrashAfterMember, moveFault, InterruptedRename: fileRename)],
            End([Old with { Path = "ITEM" }], moves: [finished]) with { EveryEffect = true }) with { TurnSize = 1 };
        foreach (var (call, step, end, moves) in new (string, Stimulus, TreeEntry[], ExpectedEffect[])[] {
                     (nameof(IRemoteWriter.UploadAsync), Write(Local, Edit, New), [New], []),
                     (nameof(IRemoteWriter.CreateFoldersAsync), S(Local, CreateFolder, D), [Old, Folder], []),
                     (nameof(IRemoteWriter.MoveAsync), fileRename, [Old with { Path = "ITEM" }], [finished]),
                     (nameof(IRemoteWriter.DeleteAsync), S(Local, Delete, I), [], []) })
            yield return Row("ReplyLost." + call, Start([Old]), [Fault(call, FaultKind.LostAfterWrite), step, Clean()], End(end, moves: moves));
        // A folder gets new capitals on the PC. Dropbox does that in two renames, and its feed is read between them.
        // The PC already has what the user wants, so only the rename in Dropbox is done.
        TreeEntry[] lower = [Folder, Child, Dir("folder/b"), File("folder/b/other", "nested")];
        TreeEntry[] upper = [.. lower.Select(e => e with { Path = D.ToUpperInvariant() + e.Path[D.Length..] })];
        var capitals = S(Local, RenameCase, D, upper[0].Path);
        var read = new Fault(nameof(IRemoteWriter.MoveAsync), 0, 1, FaultKind.ReadBetweenRenames);
        var written = EditedChild with { Path = upper[1].Path, Modified = Epoch.AddDays(1) };
        // The same with a file of the folder edited on the PC meanwhile: that edit goes up, and nothing else changes. The log names the file as it was last synced.
        foreach (var (id, edit) in new (string, Stimulus?)[] { ("", null), (".FileEdited", Write(Local, Edit, written)) })
        {
            var rename = new ExpectedEffect(Remote, Op.RenameCaseRemote, D, upper[0].Path);
            yield return Row("FolderCapitalsRenamed.ReadBetween" + id, Start(lower), [new InjectFault(A, read, OnFire: edit), capitals with { Settle = true }],
                (edit == null ? End(upper, moves: [rename]) : End([upper[0], written, .. upper[2..]], moves: [rename, new(Remote, Op.Upload, C)])) with { EveryEffect = true });
        }
        // The file is edited in Dropbox after its new name was decided here and before Dropbox carries that out. Only Dropbox changed the content, so it comes down, whatever its time is.
        var onTheWay = new Fault(nameof(IRemoteWriter.MoveAsync), 0, 1, FaultKind.EditedOnTheWay);
        foreach (var (id, name, sent, target) in new[] { ("FileMoved", Move, Op.MoveRemote, "moved"), ("FileCapitalsRenamed", RenameCase, Op.RenameCaseRemote, "ITEM") })
            foreach (var (time, days) in new[] { ("Later", 1), ("Same", 0), ("Earlier", -1) })
            {
                var edit = New with { Modified = Epoch.AddDays(days) };
                yield return Row($"{id}.EditedOnTheWay.{time}Time", Start([Old]), [new InjectFault(A, onTheWay, OnFire: Write(Remote, Edit, edit)), S(Local, name, I, target, settle: true)],
                    End([edit with { Path = target }], moves: [new(Remote, sent, I, target)]));
            }
        yield return Row("TooManyFilesForOneMove", Start([Folder, Child]), [Fault(nameof(IRemoteWriter.MoveAsync), FaultKind.TooManyFiles), S(Local, Move, D, "moved", settle: true)],
            End([Dir("moved"), Child with { Path = "moved/child" }], moves: [Followed(C, "moved/child")]));
    }

    // A Dropbox file renamed to an ignored name leaves the PC. The same file back under another name returns from the bin, a move and not a download; edited meanwhile, it is downloaded.
    private static IEnumerable<CaseRow> Returned()
    {
        const string away = "away", back = "returned";
        var start = Start([Old], rules: new([], IgnoreRule.Parse("FileName:" + away)));
        Stimulus leave = S(Remote, Move, I, away, settle: true), arrive = S(Remote, Move, away, back, settle: true);
        yield return Row("ReturnedInDropbox.File", start, [leave, arrive],
            End([Old with { Path = back }], moves: [new(Local, Op.MoveLocal, I, back)]));
        yield return Row("ReturnedInDropbox.EditedFile", start, [leave, Write(Remote, Edit, New with { Path = away }, true), arrive], End([New with { Path = back }]));
    }

    private static IEnumerable<CaseRow> Churn()
    {
        yield return Row("SafeSave", Start([Old]), [Write(Local, SafeSave, New, true)], End([New]));
        yield return Row("RepairRequestedTwice", Start([Old]), [Write(Local, Edit, New), S(Local, Repair), S(Local, Repair, settle: true)], End([New]));
        yield return Row("RepairRepeated", Start([Old]), [S(Local, Repair, settle: true), S(Local, Repair, settle: true)], End([Old]));
        var quiet = File("quiet", "independent");
        yield return Row("EditedTwiceWhileDropboxAdds", Start([Old]), [Write(Local, Edit, File(I, "intermediate")), Write(Remote, CreateFile, quiet), Write(Local, Edit, New, true)],
            End([New, quiet]));
    }

    private static CaseRow Two(string id, WorldKind world, TreeEntry[] pc, PairStart a, PairStart b, CaseStep[] steps, ExpectedPair endA, ExpectedPair endB) =>
        new(id, world, new(pc, [a, b]), steps, [endA, endB]);
    private static IEnumerable<CaseRow> Overlap()
    {
        var root = Dir("Child"); var nested = Old with { Path = "Child/item" }; TreeEntry[] outer = [root, nested];
        TreeEntry[] renamed = [Old with { Path = "renamed" }];
        yield return Two("SameFolderTwice.FileRenamed", WorldKind.IdenticalRoots, [Old], Pair(A, [Old]), Pair(B, [Old]),
            [S(Remote, Move, I, renamed[0].Path, settle: true, pair: B)], End(renamed, moves: [Followed(I, renamed[0].Path)]),
            End(renamed, pair: B, moves: [new(Local, Op.MoveLocal, I, renamed[0].Path)])) with { TurnSize = 1 };
        yield return Two("SameFolderTwice.FileDeleted", WorldKind.IdenticalRoots, [Old], Pair(A, [Old]), Pair(B, [Old]), [S(Remote, Delete, I, settle: true)],
            End([]), End([], pair: B));
        foreach (var (id, src) in new[] { ("InnerPair.FolderMoved", "tree"), ("InnerPair.SubfolderMoved", "tree/part") })
        {
            var parents = src.Contains('/') ? new[] { Dir("tree") } : [];
            TreeEntry[] inside = [.. parents, Dir(src), Old with { Path = src + "/item" }];
            TreeEntry[] outside = [root, .. inside.Select(x => x with { Path = root.Path + "/" + x.Path })];
            TreeEntry[] end = [.. parents, Dir("moved"), Old with { Path = "moved/item" }];
            yield return Two(id, WorldKind.Nested, outside, Pair(A, outside), Pair(B, inside),
                [S(Local, Move, src, "moved", settle: true, pair: B)], End([root, .. end.Select(x => x with { Path = "Child/" + x.Path })], moves: [Followed("Child/" + src, "Child/moved")]),
                End(end, pair: B, moves: [Followed(src, "moved")]));
        }
        TreeEntry[] before = [root, Dir("Child/tree"), Old with { Path = "Child/tree/item" }]; TreeEntry[] inner = [Dir("tree"), Old with { Path = "tree/item" }];
        var after = Replacement with { Path = "Child/tree" };
        yield return Two("InnerPair.FolderReplacedByFile", WorldKind.Nested, before, Pair(A, before), Pair(B, inner),
            [Write(Remote, ReplaceFolderWithFile, after, true)], End([root, after]),
            End([after with { Path = "tree" }], pair: B));
    }

    private static IEnumerable<CaseRow> Risks()
    {
        var alias = New with { Path = "alias" };
        yield return Row("HardLinkedFile.Edited", Start([Old]), [S(Local, HardLink, I, alias.Path, settle: true), Write(Local, Edit, New, true)],
            End([New, alias]));
    }
    private static IEnumerable<CaseRow> Guarded()
    {
        foreach (var (id, guard, key) in new[] { ("FolderDeletedInDropbox.UnreadableChild", Child with { Access = EntryAccess.Unreadable }, FailLocalUnreadable),
                     ("FolderDeletedInDropbox.LinkedChild", Link(C), FailSkipped) })
        {
            var other = Dir("other"); var sibling = File("other/item", "independent");
            TreeEntry[] targets = guard.Access == EntryAccess.ReparseLink ? [LinkTarget] : [];
            yield return Row(id, Start([.. targets, Folder, guard, Free, other, sibling], [.. targets, Folder, Free, other, sibling]),
                [S(Remote, Delete, other.Path), S(Remote, Delete, D, settle: true)], End([.. targets, Folder, guard],
                    [.. targets, Folder], [N(D, InfoFolderKept), N(C, key)], EndState.Failing));
        }
        foreach (var (id, side, guard, key) in new[] { ("FolderReplacedByFile.LinkInside", Local, Link(C), FailSkipped),
                     ("FolderReplacedByFile.UnreadablePcChild", Local, Child with { Access = EntryAccess.Unreadable }, FailLocalUnreadable),
                     ("FolderReplacedByFile.UnreadableDropboxChild", Remote, Child with { Access = EntryAccess.Unreadable }, FailRemoteUnreadable) })
        {
            TreeEntry[] targets = guard.Access == EntryAccess.ReparseLink ? [LinkTarget] : [];
            TreeEntry[] protectedTree = [.. targets, Folder, guard], unprotectedTree = [.. targets, Folder], replacedTree = [.. targets, Replacement];
            bool pc = side == Local;
            yield return Row(id, Start(pc ? protectedTree : unprotectedTree, pc ? unprotectedTree : protectedTree),
                [Write(pc ? Remote : Local, ReplaceFolderWithFile, Replacement, true)], End(pc ? protectedTree : replacedTree,
                    pc ? replacedTree : protectedTree, [N(D, FailKindDiffers), N(C, key)], EndState.Failing));
        }
        var link = Link("folder/link");
        // What the folder holds that is not synced does not keep Dropbox from getting the move.
        yield return Row("FolderWithLinkMoved", Start([LinkTarget, Folder, link], [LinkTarget, Folder]), [S(Local, Move, D, "moved", settle: true)],
            End([LinkTarget, Dir("moved"), link with { Path = "moved/link" }], [LinkTarget, Dir("moved")], [N("moved/link", FailSkipped)], EndState.Failing, moves: [Followed(D, "moved")]));
    }

    private static IEnumerable<CaseRow> RecoveryEvents()
    {
        foreach (var (id, remove) in new[] { ("FileInUse.DeletedInDropbox", true), ("FileInUse.EditedInDropbox", false) })
        {
            yield return Row(id, Start([Old]), [S(Local, OpenInUse, I), remove ? S(Remote, Delete, I) : Write(Remote, Edit, New),
                new Restart(A, RestartKind.Clean),
                S(Local, CloseInUse, I), S(Local, Repair, settle: true)], End(remove ? [] : [New]));
        }
        yield return Row("FileInUse.FolderDeletedInDropbox", Start([Folder, Child]), [S(Local, OpenInUse, C), Write(Remote, Edit, EditedChild),
            Write(Local, CreateFile, Old), S(Remote, Delete, D), S(Local, CloseInUse, C), S(Local, Repair, settle: true)],
            End([Old]));
        foreach (var (id, move) in new[] { ("ReplyLost.MoveThenNameReused", true), ("ReplyLost.DeleteThenNameReused", false) })
        {
            var moved = Old with { Path = "moved" }; var successor = File(I, "successor at original name");
            var fault = new Fault(move ? nameof(IRemoteWriter.MoveAsync) : nameof(IRemoteWriter.DeleteAsync), 0, 1, FaultKind.LostAfterWrite);
            yield return Row(id, Start([Old]), [new InjectFault(A, fault, OnFire: Write(Remote, CreateFile, successor)),
                move ? S(Local, Move, I, moved.Path, settle: true) : S(Local, Delete, I, settle: true)],
                End(move ? [moved, successor] : [successor]));
        }
    }

    private static IEnumerable<CaseRow> WorldEvents()
    {
        var root = Dir("Child"); var nested = Old with { Path = "Child/item" };
        yield return new("InnerPair.Removed", WorldKind.Nested, new([root], [Pair(A, [root]), Pair(B, [])]),
            [new RemovePair(B), Write(Local, CreateFile, nested, true)], [End([root, nested])]);
        yield return new("InnerPair.Added", WorldKind.Nested, new([root], [Pair(A, [root])]),
            [new AddPair(B, Pair(B, [])), Write(Remote, CreateFile, Old, true, B)],
            [End([root, nested]), End([Old], pair: B)]);
        var tick = TimeSpan.FromTicks(1);
        yield return Row("RemovableDrive.BinTrim", Start([Old]), [S(Remote, Delete, I, settle: true),
            new TrimBin(A, [new(File("expired", "old bin file"), -tick), new(Dir("boundary"), TimeSpan.Zero), new(File("recent", "new bin file"), tick)],
                ["boundary", "recent"], true)], End([]));
        foreach (var family in new[] { RandomFamily.FolderDeletes, RandomFamily.Exclusions, RandomFamily.FaultsAndRestarts, RandomFamily.Churn, RandomFamily.OverlappingPairs })
            yield return new(family.ToString(), WorldKind.Nested, new([root], [Pair(A, [root]), Pair(B, [])]), [],
                [End([]), End([], pair: B)], Random: new(family, []));
    }
}
