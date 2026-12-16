using System.Text;
using SyncShark.Core.Tests.Fakes;
using static SyncShark.Core.Tests.Convergence.StimulusKind;
using static SyncShark.Core.Contracts.Side;
using static SyncShark.Core.Contracts.Op;
using static SyncShark.Core.Contracts.TextKey;

namespace SyncShark.Core.Tests.Convergence;

public static class CasesB
{
    public static IEnumerable<CaseRow> Rows => Folders().Concat(Scope()).Concat(Recovery()).Concat(Churn()).Concat(Overlap()).Concat(Risks()).Concat(Guarded()).Concat(RecoveryEvents()).Concat(WorldEvents()).Concat(CoveredCases());

    private const string A = "A", B = "B", D = "folder", C = "folder/child", F = "folder/free", I = "item";
    private static readonly DateTimeOffset Epoch = DateTimeOffset.UnixEpoch;
    private static TreeEntry File(string path, string content) => new(path, Encoding.UTF8.GetBytes(content), Epoch);
    private static readonly TreeEntry LinkTarget = Dir("target");
    private const string VolumeRootCoverage = "Only a volume-root pair contains the drive-root bin. These worlds are subfolders; PathScopeChecks owns the volume-root exclusion.";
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
    private static ExpectedEffect L(Op op, string path, string? target = null) => new(Local, op, path, target);
    private static ExpectedEffect R(Op op, string path, string? target = null) => new(Remote, op, path, target);
    private static ExpectedNotice N(string path, TextKey key) => new(path, key);
    private static ExpectedPair End(TreeEntry[] pc, ExpectedEffect[] effects, TreeEntry[]? remote = null, ExpectedNotice[]? notes = null,
        EndState state = EndState.Converged, string pair = A, TextKey? error = null) => new(pair, state, pc, remote ?? pc, effects, notes ?? [], [], error);
    private static CaseRow Row(string id, StartState start, CaseStep[] steps, ExpectedPair end) => new(id, WorldKind.Single, start, steps, [end]);
    private static CaseRow Dropped(string id, string reason) => new(id, WorldKind.Single, Start([]), [], [], reason);
    private static PairRules Exclude(Side side, string path) => new([new(path, side == Local ? Kept.Local : Kept.Remote)], []);
    private static InjectFault Fault(string call, FaultKind kind) => new(A, new(call, 0, 1, kind));
    private static Restart Clean() => new(A, RestartKind.Clean, Settle: true);

    private static IEnumerable<CaseRow> Folders()
    {
        var deleted = S(Remote, Delete, D, settle: true);
        yield return Row("G5.Delete.Plain", Start(Tree), [deleted], End([], [L(DeleteLocal, D)]));
        yield return Row("G5.Delete.DeadExclusion", Start([Folder], rules: Exclude(Local, C)), [deleted], End([], [L(DeleteLocal, D)]));
        yield return Row("G5.Delete.Ignored", Start(Tree, [Folder, Free], rules: new([], IgnoreRule.Parse("FileName:child"))),
            [deleted], End([], [L(DeleteLocal, D)]));
        yield return Row("G5.Delete.Excluded", Start(Tree, [Folder, Free], rules: Exclude(Local, C)), [deleted],
            End([Folder, Child], [L(DeleteLocal, F), R(CreateRemoteFolder, D)], [Folder], [N(D, InfoFolderKept)]));
        var sub = Dir("folder/b"); var keep = File("folder/b/excluded", "keep"); var other = File("folder/b/other", "nested sibling");
        yield return Row("G5.PartialFolderDelete", Start([Folder, sub, Free, other], [Folder, sub, Free, other, keep], Exclude(Remote, keep.Path)),
            [S(Local, Delete, D, settle: true)], End([Folder, sub], [R(DeleteRemote, F), R(DeleteRemote, other.Path),
                L(CreateLocalFolder, D), L(CreateLocalFolder, sub.Path)], [Folder, sub, keep], [N(D, InfoFolderKept), N(sub.Path, InfoFolderKept)])) with { TurnSize = Tree.Length };
        yield return Row("G5.Delete.DeadDropboxExclusion", Start([Folder, sub, Free, other], rules: Exclude(Remote, keep.Path)),
            [S(Local, Delete, D, settle: true)], End([], [R(DeleteRemote, D)])) with { TurnSize = Tree.Length };
        foreach (var (id, op) in new[] { ("Delete.Edited", Edit), ("HeldDifferingIdHandoff", SafeSave) })
            yield return Row("G5." + id, Start(Tree), [Write(Local, op, EditedChild), deleted],
                End([Folder, EditedChild], [L(DeleteLocal, F), R(CreateRemoteFolder, D), R(Upload, C)]));
        foreach (var side in new[] { Local, Remote })
        {
            var create = side == Local ? R(CreateRemoteFolder, D) : L(CreateLocalFolder, D);
            var copy = side == Local ? R(Upload, C) : L(Download, C);
            yield return Row("G5.A02ChildlessFolderCreate" + side, Start([]), [S(side, CreateFolder, D, settle: true)], End([Folder], [create]));
            yield return Row("G5.A02PopulatedFolderCreate" + side, Start([]), [S(side, CreateFolder, D), Write(side, CreateFile, Child, true)], End([Folder, Child], [create, copy]));
        }
        // An outer-pair move crosses the inner root in a single rename, without separate child-create events.
        var root = Dir("Child"); var incoming = Dir("incoming"); var inside = Child with { Path = "incoming/child" };
        TreeEntry[] original = [root, incoming, inside];
        yield return Two("G5.A02OutsideFolderMovedInWithoutChildReports", WorldKind.Nested, original, Pair(A, original), Pair(B, []),
            [S(Local, Move, "incoming", "Child/folder", settle: true)], End([root, Dir("Child/folder"), inside with { Path = "Child/folder/child" }], [R(MoveRemote, "incoming", "Child/folder")]),
            End([Folder, Child], [R(CreateRemoteFolder, D), R(Upload, C)], pair: B));
        yield return Row("G5.A02AddOnlyPopulationNeverDeletes", Start([Folder, Free]), [Write(Local, CreateFile, Child, true)], End(Tree, [R(Upload, C)]));
        yield return Row("G5.A08FileToFolderOnCloud", Start([Replacement]), [S(Remote, ReplaceFileWithFolder, D), Write(Remote, CreateFile, Child, true)],
            End([Folder, Child], [L(DeleteLocal, D), L(Download, C)]));
        foreach (var (id, side) in new[] { ("A08FolderToFileOnPc", Local), ("A08FolderToFileOnCloud", Remote) })
            yield return Row("G5." + id, Start(Tree), [Write(side, ReplaceFolderWithFile, Replacement, true)], End([Replacement], side == Local
                ? [R(DeleteRemote, D), R(Upload, D)] : [L(Download, D)]));
        foreach (var side in new[] { Local, Remote })
        {
            bool pc = side == Local;
            yield return Row("G5.A08ProtectedExclusion" + (pc ? "Pc" : "Cloud"), Start([Folder, Child], rules: Exclude(side, C)),
                [Write(pc ? Remote : Local, ReplaceFolderWithFile, Replacement, true)], End(pc ? [Folder, Child] : [Replacement], [],
                    pc ? [Replacement] : [Folder, Child], [N(D, FailKindDiffers)], EndState.Failing));
        }
        yield return Dropped("G5.A08ProtectedLinkCloud", "The legacy protected-replacement hold was removed. Dropbox cannot host a PC reparse link; G5.A08ProtectedLinkPc covers the applicable skip.");
        yield return Dropped("G5.A08CompetingRecoveredFolder", "Keep-both recovery was removed.");
        yield return Row("G5.L4.NoBaseKindDiffers", Start([Folder], [Replacement]), [S(Local, Repair, settle: true)],
            End([Folder], [], notes: [N(D, InfoTiePcWon)]));
        var a = File(I, "before"); var b = File(I, "after!");
        yield return Row("G5.StandaloneDeleteHashesPc", Start([a]), [Write(Local, EditKeepingSizeAndTime, b), S(Remote, Delete, I, settle: true)], End([b], [R(Upload, I)]));
    }

    private static IEnumerable<CaseRow> Scope()
    {
        foreach (var (id, rule, path) in new[] { ("Ignore", "FileName:item", I), ("A29DotTildePrefix", "FileNamePrefix:~$", "~$draft"),
                     ("A29FileExtension", "FileExtension:.tmp", "report.tmp"), ("A29FileName", "FileName:note", "note"), ("A29FolderName", "FolderName:cache", "cache/item") })
        {
            TreeEntry[] pc = path.Contains('/') ? [Dir("cache"), File(path, "local ignored")] : [File(path, "local ignored")];
            TreeEntry[] remote = path.Contains('/') ? [Dir("cache"), File(path, "remote ignored")] : [File(path, "remote ignored")];
            yield return Row("G6." + id, Start(pc, remote, rules: new([], IgnoreRule.Parse(rule))), [S(Local, Repair, settle: true)], End(pc, [], remote));
        }
        foreach (var id in new[] { "ExcludeKeep", "A28ExcludeKeepPc", "A28ExcludeKeepCloud" })
            yield return Dropped("G6." + id, "Public folder Save and Sync again are covered by ExclusionLoopChecks.EndToEnd.");
        yield return Row("G6.MoveOutside", Start([Old, Folder], [Old], rules: Exclude(Local, D)), [S(Local, Move, I, C, settle: true)],
            End([Folder, Old with { Path = C }], [R(DeleteRemote, I)], []));
        yield return Row("G6.A50ExclusionEffectiveBeforeNextEntry", Start([]), [S(Local, AddExclusion, I), Write(Local, CreateFile, Old, true)], End([Old], [], []));
        yield return Row("G6.L87ScopeChangeAtIntake", Start([]), [S(Local, SetIgnores, "FileName:item"), Write(Remote, CreateFile, Old, true),
            S(Local, SetIgnores, "none", settle: true)], End([Old], [L(Download, I)]));
        var invalid = File("CON.txt", "only on provider");
        yield return Row("G6.ForbiddenName", Start([], [invalid]), [S(Local, Repair, settle: true)], End([], [], [invalid], [N(invalid.Path, FailNameForbidden)], EndState.Failing));
        var skippedLink = End([LinkTarget, Link(I)], [], [LinkTarget], [N(I, FailSkipped)], EndState.Failing);
        yield return Row("G6.A30Junction", Start([LinkTarget]), [new CreateJunction(A, I, LinkTarget.Path, true)], skippedLink);
        yield return Row("G6.A30SymbolicLink", Start([LinkTarget]), [S(Local, CreateReparseLink, I, LinkTarget.Path, settle: true)], skippedLink);
        yield return Row("G6.Placeholder", Start([]), [S(Local, CreatePlaceholder, I, settle: true)],
            End([new(I, [], Access: EntryAccess.Placeholder)], [], [], [N(I, FailSkipped)], EndState.Failing));
    }

    private static IEnumerable<CaseRow> Recovery()
    {
        InjectFault OlderUploadRace(string path, StimulusKind op) => new(A, new(nameof(IRemoteWriter.UploadAsync), 0, 1, FaultKind.Changed),
            OnFire: Write(Remote, op, File(path, "racing bytes") with { Modified = Epoch.AddDays(-1) }));
        foreach (var (id, call, kind, side) in new[] { ("A08StageFailureBeforeRemoval", nameof(IRemoteReader.DownloadAsync), FaultKind.LostBeforeWrite, Remote),
                     ("A08SoleSmallUploadSourceUnreadable", "OpenRead", FaultKind.AccessDenied, Local),
                     ("A08RetryCreateOnly", nameof(IRemoteWriter.UploadAsync), FaultKind.LostBeforeWrite, Local) })
            yield return Row("G7." + id, Start(Tree), [Fault(call, kind), Write(side, ReplaceFolderWithFile, Replacement), S(Local, Repair, settle: true)],
                End([Replacement], side == Local ? [R(DeleteRemote, D), R(Upload, D)] : [L(Download, D)]));
        yield return Row("G7.A08FinishRefusedAfterFolderRemoval", Start(Tree), [OlderUploadRace(D, CreateFile), Write(Local, ReplaceFolderWithFile, Replacement), S(Local, Repair, settle: true)],
            End([Replacement], [R(DeleteRemote, D), R(Upload, D)], notes: [N(D, InfoNewestPcWon)]));
        foreach (var call in new[] { "Recycle", "OpenRead" })
            yield return Row("G7.RefusedRemoval." + call, Start([Old]), [Fault(call, FaultKind.AccessDenied), S(Remote, Delete, I), S(Local, Repair, settle: true)], End([], [L(DeleteLocal, I)]));
        yield return Row("G7.A39CloudRefusal", Start([Old]), [OlderUploadRace(I, Edit), Write(Local, Edit, New, true)], End([New], [R(Upload, I)], notes: [N(I, InfoNewestPcWon)]));
        var moved = Old with { Path = "moved" }; var moveFault = new Fault(nameof(IRemoteWriter.MoveAsync), 0, 1, FaultKind.LostAfterWrite);
        yield return Row("G7.L109CrashAfterMoveBeforeSave", Start([Old]), [new InjectFault(A, moveFault), S(Local, Move, I, moved.Path),
            new Restart(A, RestartKind.CrashAfterMember, moveFault, true)], End([moved], []));
        // Loop recovery after re-inclusion of a Not synced folder whose clean base is the Dropbox copy: newest wins picks Dropbox over the older PC edit;
        // dying between recycling the PC edit and installing Dropbox's copy must not read as a PC delete of a synced file.
        var notSyncedEdit = File(C, "edited while not synced") with { Modified = Epoch.AddDays(-1) };
        yield return Row("G7.SyncAgainKillAfterRecycle", Start(Tree), [S(Local, AddExclusion, D, settle: true), Write(Local, Edit, notSyncedEdit, true),
            new KillAfterRecycle(A, C), S(Local, RemoveExclusion, D), Clean()], End(Tree, [L(Download, C)]));
        // The same Sync again whose download fails because the user deleted the PC file meanwhile: the retry honours the delete.
        yield return Row("G7.SyncAgainDeleteDuringFailedDownload", Start(Tree), [S(Local, AddExclusion, D, settle: true), Write(Local, Edit, notSyncedEdit, true),
            new DuringDownload(S(Local, Delete, C)), S(Local, RemoveExclusion, D, settle: true)], End([Folder, Free], [R(DeleteRemote, C)]));
        yield return Row("G7.A18RestartAfterParentBinding", Start([Folder, Child]), [S(Local, Move, D, "moved"), Clean()],
            End([Dir("moved"), Child with { Path = "moved/child" }], [R(MoveRemote, D, "moved")]));
        yield return Row("G7.A02RestartAfterCreateBeforeListing", Start([]), [S(Remote, CreateFolder, D), Write(Remote, CreateFile, Child), Clean()],
            End([Folder, Child], [L(CreateLocalFolder, D), L(Download, C)]));
        yield return Row("G7.ResumeReplay", Start([Old]), [Write(Local, Edit, New), S(Local, Repair), Clean()], End([New], [R(Upload, I)]));
        yield return Dropped("G7.UnknownEffectReadbacks", "Lost effects settle through observations, not read-back jobs.");
        foreach (var id in new[] { "A38JournalGap", "A38JournalReset" })
            yield return Dropped("G7." + id, "VolumeFeedChecks owns this check; World cannot cut a real journal.");
        yield return Row("G7.A38CloudCursorReset", Start([Old]), [Fault(nameof(IRemoteReader.ContinueAsync), FaultKind.CursorReset), Write(Remote, Edit, New, true)], End([New], [L(Download, I)]));
        yield return Row("G7.CursorLoss", Start([Old]), [Write(Remote, Edit, New), new Restart(A, RestartKind.LoseCursor, Settle: true)], End([New], [L(Download, I)]));
        yield return Row("G7.F-a.Read", Start([Old]), [Fault(nameof(IRemoteReader.ContinueAsync), FaultKind.RateLimited), Write(Remote, Edit, New, true)], End([New], [L(Download, I)]));
        yield return Row("G7.F-g.ListingInterrupted", Start(Tree), [new InjectFault(A, new(nameof(IRemoteReader.ListAsync), 1, 1, FaultKind.ListingFailed)),
            Write(Local, Edit, EditedChild), S(Local, Repair, settle: true)], End([Folder, EditedChild, Free], [R(Upload, C)]));
        foreach (var (id, call, kind) in new[] { ("F-a.Write", nameof(IRemoteWriter.UploadAsync), FaultKind.RateLimited),
                     ("F-b", nameof(IRemoteWriter.UploadAsync), FaultKind.NamespaceBusy), ("F-d", nameof(IRemoteWriter.UploadAsync), FaultKind.LostBeforeWrite) })
            yield return Row("G7." + id, Start([Old]), [Fault(call, kind), Write(Local, Edit, New), S(Local, Repair, settle: true)], End([New], [R(Upload, I)]));
        yield return Row("G7.F-e", Start([Old]), [OlderUploadRace(I, Edit), Write(Local, Edit, New), S(Local, Repair, settle: true)],
            End([New], [R(Upload, I)], notes: [N(I, InfoNewestPcWon)]));
        foreach (var (call, step, end, effects) in new (string, Stimulus, TreeEntry[], ExpectedEffect[])[] {
                     (nameof(IRemoteWriter.UploadAsync), Write(Local, Edit, New), [New], []),
                     (nameof(IRemoteWriter.CreateFoldersAsync), S(Local, CreateFolder, D), [Old, Folder], []),
                     (nameof(IRemoteWriter.MoveAsync), S(Local, RenameCase, I, "ITEM"), [Old with { Path = "ITEM" }], [R(RenameCaseRemote, I, "ITEM")]),
                     (nameof(IRemoteWriter.DeleteAsync), S(Local, Delete, I), [], []) })
            yield return Row("G7.F-c." + call, Start([Old]), [Fault(call, FaultKind.LostAfterWrite), step, Clean()], End(end, effects));
        yield return Row("G7.F-j.MoveTooManyFiles", Start([Folder, Child]), [Fault(nameof(IRemoteWriter.MoveAsync), FaultKind.TooManyFiles), S(Local, Move, D, "moved", settle: true)],
            End([Dir("moved"), Child with { Path = "moved/child" }], [R(CreateRemoteFolder, "moved"), R(MoveRemote, C, "moved/child"), R(DeleteRemote, D)]));
    }

    private static IEnumerable<CaseRow> Churn()
    {
        yield return Row("G8.SafeSave", Start([Old]), [Write(Local, SafeSave, New, true)], End([New], [R(Upload, I)]));
        yield return Row("G8.ConcurrentRepair", Start([Old]), [Write(Local, Edit, New), S(Local, Repair), S(Local, Repair, settle: true)], End([New], [R(Upload, I)]));
        yield return Row("G8.RepeatRepair", Start([Old]), [S(Local, Repair, settle: true), S(Local, Repair, settle: true)], End([Old], []));
        var quiet = File("quiet", "independent");
        yield return Row("G8.Churn", Start([Old]), [Write(Local, Edit, File(I, "intermediate")), Write(Remote, CreateFile, quiet), Write(Local, Edit, New, true)],
            End([New, quiet], [R(Upload, I), L(Download, quiet.Path)]));
    }

    private static CaseRow Two(string id, WorldKind world, TreeEntry[] pc, PairStart a, PairStart b, CaseStep[] steps, ExpectedPair endA, ExpectedPair endB) =>
        new(id, world, new(pc, [a, b]), steps, [endA, endB]);
    private static IEnumerable<CaseRow> Overlap()
    {
        var root = Dir("Child"); var nested = Old with { Path = "Child/item" }; TreeEntry[] outer = [root, nested];
        TreeEntry[] renamed = [Old with { Path = "renamed" }];
        yield return Two("A50SharedFileRename", WorldKind.IdenticalRoots, [Old], Pair(A, [Old]), Pair(B, [Old]),
            [S(Remote, Move, I, renamed[0].Path, settle: true, pair: B)], End(renamed, [R(MoveRemote, I, renamed[0].Path)]),
            End(renamed, [L(MoveLocal, I, renamed[0].Path)], pair: B)) with { TurnSize = 1 };
        // Planned case: A50IdenticalRootsPreserveSoleCopy.
        yield return Two("A50SoleCopy", WorldKind.IdenticalRoots, [Old], Pair(A, [Old]), Pair(B, [Old]), [S(Remote, Delete, I, settle: true)],
            End([], [L(DeleteLocal, I)]), End([], [R(DeleteRemote, I)], pair: B));
        foreach (var (id, src) in new[] { ("A50WholeMoveProtected", "tree"), ("A50PartialMoveProtected", "tree/part") })
        {
            var parents = src.Contains('/') ? new[] { Dir("tree") } : [];
            TreeEntry[] inside = [.. parents, Dir(src), Old with { Path = src + "/item" }];
            TreeEntry[] outside = [root, .. inside.Select(x => x with { Path = root.Path + "/" + x.Path })];
            TreeEntry[] end = [.. parents, Dir("moved"), Old with { Path = "moved/item" }];
            yield return Two("G9." + id, WorldKind.Nested, outside, Pair(A, outside), Pair(B, inside),
                [S(Local, Move, src, "moved", settle: true, pair: B)], End([root, .. end.Select(x => x with { Path = "Child/" + x.Path })], [R(MoveRemote, "Child/" + src, "Child/moved")]),
                End(end, [R(MoveRemote, src, "moved")], pair: B));
        }
        TreeEntry[] before = [root, Dir("Child/tree"), Old with { Path = "Child/tree/item" }]; TreeEntry[] inner = [Dir("tree"), Old with { Path = "tree/item" }];
        var after = Replacement with { Path = "Child/tree" };
        yield return Two("G9.A50ReplacementRetainsFolder", WorldKind.Nested, before, Pair(A, before), Pair(B, inner),
            [Write(Remote, ReplaceFolderWithFile, after, true)], End([root, after], [L(Download, after.Path)]),
            End([after with { Path = "tree" }], [R(DeleteRemote, "tree"), R(Upload, "tree")], pair: B));
    }

    private static IEnumerable<CaseRow> Risks()
    {
        var alias = New with { Path = "alias" };
        yield return Row("RISK7.HardLinkRestat", Start([Old]), [S(Local, HardLink, I, alias.Path, settle: true), Write(Local, Edit, New, true)],
            End([New, alias], [R(Upload, alias.Path), R(Upload, I), R(Upload, alias.Path)]));
    }
    private static IEnumerable<CaseRow> Guarded()
    {
        foreach (var (id, guard, key) in new[] { ("A16IndependentFolderContinues", Child with { Access = EntryAccess.Unreadable }, FailLocalUnreadable),
                     ("A14LinkOnDeletingSide", Link(C), FailSkipped) })
        {
            var other = Dir("other"); var sibling = File("other/item", "independent");
            TreeEntry[] targets = guard.Access == EntryAccess.ReparseLink ? [LinkTarget] : [];
            yield return Row("G5." + id, Start([.. targets, Folder, guard, Free, other, sibling], [.. targets, Folder, Free, other, sibling]),
                [S(Remote, Delete, other.Path), S(Remote, Delete, D, settle: true)], End([.. targets, Folder, guard], [L(DeleteLocal, other.Path), L(DeleteLocal, F), R(CreateRemoteFolder, D)],
                    [.. targets, Folder], [N(D, InfoFolderKept), N(C, key)], EndState.Failing));
        }
        foreach (var (id, side, guard, key) in new[] { ("A08ProtectedLinkPc", Local, Link(C), FailSkipped),
                     ("A08UnreadablePcChild", Local, Child with { Access = EntryAccess.Unreadable }, FailLocalUnreadable),
                     ("A08CloudReplacementKnownUnreadable", Remote, Child with { Access = EntryAccess.Unreadable }, FailRemoteUnreadable) })
        {
            TreeEntry[] targets = guard.Access == EntryAccess.ReparseLink ? [LinkTarget] : [];
            TreeEntry[] protectedTree = [.. targets, Folder, guard], unprotectedTree = [.. targets, Folder], replacedTree = [.. targets, Replacement];
            bool pc = side == Local;
            yield return Row("G5." + id, Start(pc ? protectedTree : unprotectedTree, pc ? unprotectedTree : protectedTree),
                [Write(pc ? Remote : Local, ReplaceFolderWithFile, Replacement, true)], End(pc ? protectedTree : replacedTree, [],
                    pc ? replacedTree : protectedTree, [N(D, FailKindDiffers), N(C, key)], EndState.Failing));
        }
        var link = Link("folder/link");
        yield return Row("G6.A30MappedLinkProtectsRemoteMove", Start([LinkTarget, Folder, link], [LinkTarget, Folder]), [S(Local, Move, D, "moved", settle: true)],
            End([LinkTarget, Dir("moved"), link with { Path = "moved/link" }], [R(MoveRemote, D, "moved")], [LinkTarget, Dir("moved")], [N("moved/link", FailSkipped)], EndState.Failing));
        foreach (var name in new[] { "$Recycle.Bin", "Recycle Bin" })
            yield return Dropped("G6.Bin." + name, VolumeRootCoverage);
    }

    private static IEnumerable<CaseRow> RecoveryEvents()
    {
        foreach (var (id, remove) in new[] { ("L110RetryInUseWrongSide", true), ("F-i.RestartWithOpenHold", false) })
        {
            var attempt = remove ? DeleteLocal : Download;
            yield return Row("G7." + id, Start([Old]), [S(Local, OpenInUse, I), remove ? S(Remote, Delete, I) : Write(Remote, Edit, New),
                new Restart(A, RestartKind.Clean),
                S(Local, CloseInUse, I), S(Local, Repair, settle: true)], End(remove ? [] : [New], [L(attempt, I)]));
        }
        yield return Row("G7.L61ChildInUseNoticeAfterParent", Start([Folder, Child]), [S(Local, OpenInUse, C), Write(Remote, Edit, EditedChild),
            Write(Local, CreateFile, Old), S(Remote, Delete, D), S(Local, CloseInUse, C), S(Local, Repair, settle: true)],
            End([Old], [R(Upload, I), L(DeleteLocal, D)]));
        yield return Dropped("G7.ClosedNotice.False", "Notice resolution was removed; notices are a view of the current failures.");
        foreach (var (id, move) in new[] { ("A42LostMoveReply", true), ("A42LostDeleteReplyOldNameReused", false) })
        {
            var moved = Old with { Path = "moved" }; var successor = File(I, "successor at original name");
            var fault = new Fault(move ? nameof(IRemoteWriter.MoveAsync) : nameof(IRemoteWriter.DeleteAsync), 0, 1, FaultKind.LostAfterWrite);
            yield return Row("G7." + id, Start([Old]), [new InjectFault(A, fault, OnFire: Write(Remote, CreateFile, successor)),
                move ? S(Local, Move, I, moved.Path, settle: true) : S(Local, Delete, I, settle: true)],
                End(move ? [moved, successor] : [successor], [L(Download, I)]));
        }
    }

    private static IEnumerable<CaseRow> WorldEvents()
    {
        var root = Dir("Child"); var nested = Old with { Path = "Child/item" };
        yield return new("G6.A50InnerPairRemovedQuietRange", WorldKind.Nested, new([root], [Pair(A, [root]), Pair(B, [])]),
            [new RemovePair(B), Write(Local, CreateFile, nested, true)], [End([root, nested], [R(Upload, nested.Path)])]);
        yield return new("G9.A50NewInnerRootEffectiveBeforeNextEntry", WorldKind.Nested, new([root], [Pair(A, [root])]),
            [new AddPair(B, Pair(B, [])), Write(Remote, CreateFile, Old, true, B)],
            [End([root, nested], [R(Upload, nested.Path)]), End([Old], [L(Download, I)], pair: B)]);
        yield return Dropped("G9.A50VolumeRootPairs", VolumeRootCoverage);
        var tick = TimeSpan.FromTicks(1);
        yield return Row("RISK6.RemovableBinAndTrim", Start([Old]), [S(Remote, Delete, I, settle: true),
            new TrimBin(A, [new(File("expired", "old bin file"), -tick), new(Dir("boundary"), TimeSpan.Zero), new(File("recent", "new bin file"), tick)],
                ["boundary", "recent"], true)], End([], [L(DeleteLocal, I)])) with { RemovableVolumeOnly = true };
        foreach (var family in new[] { RandomFamily.FolderDeletes, RandomFamily.Exclusions, RandomFamily.FaultsAndRestarts, RandomFamily.Churn, RandomFamily.OverlappingPairs })
            yield return new(family.ToString(), WorldKind.Nested, new([root], [Pair(A, [root]), Pair(B, [])]), [],
                [End([], []), End([], [], pair: B)], Random: new(family, []));
    }
    private static IEnumerable<CaseRow> CoveredCases()
    {
        foreach (var (id, coverage) in new[] {
            ("RISK5.ExcludedDescendant", "G5.Delete.Excluded"), ("G5.A13R1ThenR2KeepLastVersion", "G5.Delete.Edited"),
            ("G5.UploadFolderReplacement", "G5.A08FolderToFileOnPc"), ("G5.A08ChildDeletesBeforeParentReplacement", "G5.A08FolderToFileOnCloud"),
            ("G6.A24MovedInUnchangedCounterpart", "G5.A02OutsideFolderMovedInWithoutChildReports"), ("G6.Links", "G6.A30SymbolicLink"),
            ("G7.PausedVolumeHistory", "G7.ResumeReplay"), ("G7.ScopePartialRepeat", "G7.ResumeReplay"), ("G8.L64ChurnOpportunity", "G8.Churn"),
            ("G5.Delete.Unreadable", "G5.A16IndependentFolderContinues"), ("G7.A39InUseHolderName", "G7.F-i.RestartWithOpenHold"),
            ("G7.FailureNewAndRefreshed", "G7.L110RetryInUseWrongSide") })
            yield return Dropped(id, "Covered by " + coverage);
    }
}
