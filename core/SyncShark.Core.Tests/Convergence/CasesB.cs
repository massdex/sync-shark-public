using System.Text;
using SyncShark.Core.Tests.Fakes;
using static SyncShark.Core.Tests.Convergence.StimulusKind;
using static SyncShark.Core.Contracts.Side;
using static SyncShark.Core.Contracts.Op;
using static SyncShark.Core.Contracts.TextKey;

namespace SyncShark.Core.Tests.Convergence;

public static class CasesB
{
    public static IEnumerable<CaseRow> Rows => Folders().Concat(Scope()).Concat(Recovery()).Concat(Churn()).Concat(Overlap()).Concat(Risks()).Concat(Guarded()).Concat(RecoveryEvents()).Concat(WorldEvents());

    private const string A = "A", B = "B", D = "folder", C = "folder/child", F = "folder/free", I = "item";
    private static readonly DateTimeOffset Epoch = DateTimeOffset.UnixEpoch;
    private static TreeEntry File(string path, string content) => new(path, Encoding.UTF8.GetBytes(content), Epoch);
    private static TreeEntry Link(string path) => new(path, null, Access: EntryAccess.ReparseLink, LinkTarget: "target");
    private static TreeEntry Dir(string path) => new(path, null);
    private static readonly TreeEntry Folder = Dir(D), Child = File(C, "original child"), Free = File(F, "free sibling"),
        Old = File(I, "before"), New = File(I, "edited bytes"), Replacement = File(D, "replacement file"), EditedChild = File(C, "changed child bytes");
    private static TreeEntry[] Tree => [Folder, Child, Free];
    private static BaseFacts Facts(TreeEntry e)
    {
        if (e.Bytes is null) return new(true, null, null, null, null, null, null, null, null);
        using var h = new global::SyncShark.Dropbox.ContentHash(); h.Append(e.Bytes);
        return new(false, null, e.Bytes.Length, e.Modified?.UtcTicks, null, null, h.Finish(), e.Bytes.Length, e.Modified?.UtcTicks);
    }
    private static PairStart Pair(string id, TreeEntry[] remote, TreeEntry[]? baseline = null, PairRules? rules = null) =>
        new(id, remote, baseline?.ToDictionary(x => PathNames.Key(x.Path), Facts), new Dictionary<string, DeletionRecord>(), FirstSyncDone: true, Rules: rules);
    private static StartState Start(TreeEntry[] pc, TreeEntry[]? remote = null, TreeEntry[]? baseline = null, PairRules? rules = null) =>
        new(pc, [Pair(A, remote ?? pc, baseline, rules)]);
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
    private static PairRules Exclude(Side side, string path) => new([new(side, path)], []);
    private static InjectFault Fault(string call, FaultKind kind) => new(A, new(call, 0, 1, kind));
    private static Restart Clean() => new(A, RestartKind.Clean, Settle: true);

    private static IEnumerable<CaseRow> Folders()
    {
        var deleted = S(Remote, Delete, D, settle: true);
        yield return Row("G5.Delete.Plain", Start(Tree), [deleted], End([], [L(DeleteLocal, D)]));
        yield return Row("G5.Delete.Ignored", Start(Tree, [Folder, Free], rules: new([], IgnoreRule.Parse("FileName:child"))),
            [deleted], End([], [L(DeleteLocal, D)]));
        foreach (var (id, remoteDelete) in new[] { ("G5.Delete.Excluded", true), ("G5.PartialFolderDelete", false), ("RISK5.ExcludedDescendant", true) })
        {
            var start = remoteDelete ? Start(Tree, [Folder, Free], rules: Exclude(Local, C)) : Start([Folder, Free], Tree, rules: Exclude(Remote, C));
            yield return Row(id, start, [S(remoteDelete ? Remote : Local, Delete, D, settle: true)], remoteDelete
                ? End([Folder, Child], [L(DeleteLocal, F), R(CreateRemoteFolder, D)], [Folder], [N(D, InfoFolderKept)])
                : End([Folder], [R(DeleteRemote, F), L(CreateLocalFolder, D)], [Folder, Child], [N(D, InfoFolderKept)]));
        }
        foreach (var (id, op) in new[] { ("Delete.Edited", Edit), ("HeldDifferingIdHandoff", SafeSave), ("A13R1ThenR2KeepLastVersion", Edit) })
            yield return Row("G5." + id, Start(Tree), [Write(Local, op, EditedChild), deleted],
                End([Folder, EditedChild], [L(DeleteLocal, F), R(CreateRemoteFolder, D), R(Upload, C)], notes: [N(D, InfoFolderKept)]));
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
            End([Folder, Child], [L(DeleteLocal, D), L(CreateLocalFolder, D), L(Download, C)]));
        foreach (var (id, side) in new[] { ("A08FolderToFileOnPc", Local), ("UploadFolderReplacement", Local),
                     ("A08FolderToFileOnCloud", Remote), ("A08ChildDeletesBeforeParentReplacement", Remote) })
            yield return Row("G5." + id, Start(Tree), [Write(side, ReplaceFolderWithFile, Replacement, true)], End([Replacement], side == Local
                ? [R(DeleteRemote, D), R(Upload, D)] : [L(Download, D)]));
        foreach (var side in new[] { Local, Remote })
        {
            bool pc = side == Local;
            yield return Row("G5.A08ProtectedExclusion" + (pc ? "Pc" : "Cloud"), Start([Folder, Child], rules: Exclude(side, C)),
                [Write(pc ? Remote : Local, ReplaceFolderWithFile, Replacement, true)], End(pc ? [Folder, Child] : [Replacement], [],
                    pc ? [Replacement] : [Folder, Child], [N(D, FailKindDiffers)], EndState.Failing));
        }
        yield return Dropped("G5.A08ProtectedLinkCloud", "The simulated Dropbox link had no provider counterpart. Reparse skips apply on the PC.");
        yield return Dropped("G5.A08CompetingRecoveredFolder", "Keep-both recovery was removed.");
        yield return Row("G5.L4.NoBaseKindDiffers", Start([Folder], [Replacement]), [S(Local, Repair, settle: true)],
            End([Folder], [], [Replacement], [N(D, FailKindDiffers)], EndState.Failing));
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
            yield return Dropped("G6." + id, "KEEP copied excluded content. An exclusion now only filters.");
        foreach (var id in new[] { "MoveOutside", "A24MovedInUnchangedCounterpart" })
            yield return Row("G6." + id, Start([Old, Folder], [Old], rules: Exclude(Local, D)), [S(Local, Move, I, C, settle: true)],
                End([Folder, Old with { Path = C }], [R(DeleteRemote, I)], []));
        yield return Row("G6.A50ExclusionEffectiveBeforeNextEntry", Start([]), [S(Local, AddExclusion, I), Write(Local, CreateFile, Old, true)], End([Old], [], []));
        yield return Row("G6.L87ScopeChangeAtIntake", Start([]), [S(Local, SetIgnores, "FileName:item"), Write(Remote, CreateFile, Old, true),
            S(Local, SetIgnores, "none", settle: true)], End([Old], [L(Download, I)]));
        var invalid = File("CON.txt", "only on provider");
        yield return Row("G6.ForbiddenName", Start([], [invalid]), [S(Local, Repair, settle: true)], End([], [], [invalid], [N(invalid.Path, LocalNameInvalid)], EndState.Failing));
        foreach (var (id, kind, target) in new[] { ("Links", CreateReparseLink, "junction"), ("A30Junction", CreateReparseLink, "junction"),
                     ("A30SymbolicLink", CreateReparseLink, "symlink"), ("Placeholder", CreatePlaceholder, "placeholder") })
            yield return Row("G6." + id, Start([]), [S(Local, kind, I, target, settle: true)], End([kind == CreatePlaceholder ? new(I, [], Access: EntryAccess.Placeholder) : Link(I) with { LinkTarget = target }], [], [], [N(I, FailSkipped)], EndState.Failing));
    }

    private static IEnumerable<CaseRow> Recovery()
    {
        foreach (var (id, call, kind, side) in new[] { ("A08StageFailureBeforeRemoval", nameof(IRemoteReader.DownloadAsync), FaultKind.LostBeforeWrite, Remote),
                     ("A08SoleSmallUploadSourceUnreadable", "OpenRead", FaultKind.AccessDenied, Local), ("A08FinishRefusedAfterFolderRemoval", nameof(IRemoteWriter.UploadAsync), FaultKind.Changed, Local),
                     ("A08RetryCreateOnly", nameof(IRemoteWriter.UploadAsync), FaultKind.LostBeforeWrite, Local) })
            yield return Row("G7." + id, Start(Tree), [Fault(call, kind), Write(side, ReplaceFolderWithFile, Replacement), S(Local, Repair, settle: true)],
                End([Replacement], side == Local ? [R(DeleteRemote, D), R(Upload, D)] : [L(Download, D)]));
        foreach (var call in new[] { "Recycle", "OpenRead" })
            yield return Row("G7.RefusedRemoval." + call, Start([Old]), [Fault(call, FaultKind.AccessDenied), S(Remote, Delete, I), S(Local, Repair, settle: true)], End([], [L(DeleteLocal, I)]));
        yield return Row("G7.A39CloudRefusal", Start([Old]), [Fault(nameof(IRemoteWriter.UploadAsync), FaultKind.Changed), Write(Local, Edit, New, true)], End([New], [R(Upload, I)]));
        var moved = Old with { Path = "moved" }; var moveFault = new Fault(nameof(IRemoteWriter.MoveAsync), 0, 1, FaultKind.LostAfterWrite);
        yield return Row("G7.L109CrashAfterMoveBeforeSave", Start([Old]), [new InjectFault(A, moveFault), S(Local, Move, I, moved.Path),
            new Restart(A, RestartKind.CrashAfterMember, moveFault, true)], End([moved], [R(MoveRemote, I, moved.Path)]));
        yield return Row("G7.A18RestartAfterParentBinding", Start([Folder, Child]), [S(Local, Move, D, "moved"), Clean()],
            End([Dir("moved"), Child with { Path = "moved/child" }], [R(MoveRemote, D, "moved")]));
        yield return Row("G7.A02RestartAfterCreateBeforeListing", Start([]), [S(Remote, CreateFolder, D), Write(Remote, CreateFile, Child), Clean()],
            End([Folder, Child], [L(CreateLocalFolder, D), L(Download, C)]));
        foreach (var id in new[] { "ResumeReplay", "PausedVolumeHistory", "ScopePartialRepeat" })
            yield return Row("G7." + id, Start([Old]), [Write(Local, Edit, New), S(Local, Repair), Clean()], End([New], [R(Upload, I)]));
        yield return Dropped("G7.UnknownEffectReadbacks", "Lost effects settle through observations, not read-back jobs.");
        foreach (var id in new[] { "A38JournalGap", "A38JournalReset" })
            yield return Dropped("G7." + id, "VolumeFeedChecks owns this check; World cannot cut a real journal.");
        yield return Row("G7.A38CloudCursorReset", Start([Old]), [Fault(nameof(IRemoteReader.ContinueAsync), FaultKind.CursorReset), Write(Remote, Edit, New, true)], End([New], [L(Download, I)]));
        yield return Row("G7.CursorLoss", Start([Old]), [Write(Remote, Edit, New), new Restart(A, RestartKind.LoseCursor, Settle: true)], End([New], [L(Download, I)]));
        yield return Row("G7.F-a.Read", Start([Old]), [Fault(nameof(IRemoteReader.ContinueAsync), FaultKind.RateLimited), Write(Remote, Edit, New, true)], End([New], [L(Download, I)]));
        yield return Row("G7.F-g.ListingInterrupted", Start(Tree), [new InjectFault(A, new(nameof(IRemoteReader.ListAsync), 1, 1, FaultKind.ListingFailed)),
            Write(Local, Edit, EditedChild), S(Local, Repair, settle: true)], End([Folder, EditedChild, Free], [R(Upload, C)]));
        foreach (var (id, call, kind) in new[] { ("F-a.Write", nameof(IRemoteWriter.UploadAsync), FaultKind.RateLimited),
                     ("F-b", nameof(IRemoteWriter.UploadAsync), FaultKind.NamespaceBusy), ("F-d", nameof(IRemoteWriter.UploadAsync), FaultKind.LostBeforeWrite),
                     ("F-e", nameof(IRemoteWriter.UploadAsync), FaultKind.Changed) })
            yield return Row("G7." + id, Start([Old]), [Fault(call, kind), Write(Local, Edit, New), S(Local, Repair, settle: true)], End([New], [R(Upload, I)]));
        foreach (var (call, step, end, effect) in new (string, Stimulus, TreeEntry[], ExpectedEffect)[] {
                     (nameof(IRemoteWriter.UploadAsync), Write(Local, Edit, New), [New], R(Upload, I)),
                     (nameof(IRemoteWriter.CreateFoldersAsync), S(Local, CreateFolder, D), [Old, Folder], R(CreateRemoteFolder, D)),
                     (nameof(IRemoteWriter.MoveAsync), S(Local, RenameCase, I, "ITEM"), [Old with { Path = "ITEM" }], R(RenameCaseRemote, I, "ITEM")),
                     (nameof(IRemoteWriter.DeleteAsync), S(Local, Delete, I), [], R(DeleteRemote, I)) })
            yield return Row("G7.F-c." + call, Start([Old]), [Fault(call, FaultKind.LostAfterWrite), step, Clean()], End(end, [effect]));
        yield return Row("G7.F-j.MoveTooManyFiles", Start([Folder, Child]), [Fault(nameof(IRemoteWriter.MoveAsync), FaultKind.TooManyFiles), S(Local, Move, D, "moved", settle: true)],
            End([Dir("moved"), Child with { Path = "moved/child" }], [R(CreateRemoteFolder, "moved"), R(Upload, "moved/child"), R(DeleteRemote, D)]));
    }

    private static IEnumerable<CaseRow> Churn()
    {
        yield return Row("G8.SafeSave", Start([Old]), [Write(Local, SafeSave, New, true)], End([New], [R(Upload, I)]));
        yield return Row("G8.ConcurrentRepair", Start([Old]), [Write(Local, Edit, New), S(Local, Repair), S(Local, Repair, settle: true)], End([New], [R(Upload, I)]));
        yield return Row("G8.RepeatRepair", Start([Old]), [S(Local, Repair, settle: true), S(Local, Repair, settle: true)], End([Old], []));
        foreach (var id in new[] { "Churn", "L64ChurnOpportunity" })
        {
            var quiet = File("quiet", "independent");
            yield return Row("G8." + id, Start([Old]), [Write(Local, Edit, File(I, "intermediate")), Write(Remote, CreateFile, quiet), Write(Local, Edit, New, true)],
                End([New, quiet], [R(Upload, I), L(Download, quiet.Path)]));
        }
    }

    private static CaseRow Two(string id, WorldKind world, TreeEntry[] pc, PairStart a, PairStart b, CaseStep[] steps, ExpectedPair endA, ExpectedPair endB) =>
        new(id, world, new(pc, [a, b]), steps, [endA, endB]);
    private static IEnumerable<CaseRow> Overlap()
    {
        var root = Dir("Child"); var nested = Old with { Path = "Child/item" }; TreeEntry[] outer = [root, nested];
        yield return Two("G9.A50.SharedRootSoleCopy", WorldKind.IdenticalRoots, [Old], Pair(A, [], [Old]), Pair(B, [Old]), [],
            End([], [L(DeleteLocal, I)]), End([], [R(DeleteRemote, I)], pair: B));
        yield return Two("G9.Delete.Nested", WorldKind.Nested, outer, Pair(A, outer), Pair(B, [Old]),
            [S(Remote, Delete, root.Path, settle: true)], End([], [L(DeleteLocal, root.Path)]), End([], [], [Old], state: EndState.Stopped, pair: B, error: FailRootChanged));
        var replacingRoot = Replacement with { Path = root.Path };
        yield return Two("G9.A36NestedRootChild", WorldKind.Nested, outer, Pair(A, outer), Pair(B, [Old]),
            [Write(Remote, ReplaceFolderWithFile, replacingRoot, true)], End([replacingRoot], [L(Download, root.Path)]),
            End([], [], [Old], state: EndState.Stopped, pair: B, error: FailRootChanged));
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
        foreach (var (id, guard, key) in new[] { ("Delete.Unreadable", Child with { Access = EntryAccess.Unreadable }, FailLocalUnreadable),
                     ("A16IndependentFolderContinues", Child with { Access = EntryAccess.Unreadable }, FailLocalUnreadable), ("A14LinkOnDeletingSide", Link(C), FailSkipped) })
        {
            var other = Dir("other"); var sibling = File("other/item", "independent");
            yield return Row("G5." + id, Start([Folder, guard, Free, other, sibling], [Folder, Free, other, sibling]),
                [S(Remote, Delete, other.Path), S(Remote, Delete, D, settle: true)], End([Folder, guard], [L(DeleteLocal, other.Path), L(DeleteLocal, F), R(CreateRemoteFolder, D)],
                    [Folder], [N(D, InfoFolderKept), N(C, key)], EndState.Failing));
        }
        foreach (var (id, side, guard, key) in new[] { ("A08ProtectedLinkPc", Local, Link(C), FailSkipped),
                     ("A08UnreadablePcChild", Local, Child with { Access = EntryAccess.Unreadable }, FailLocalUnreadable),
                     ("A08CloudReplacementKnownUnreadable", Remote, Child with { Access = EntryAccess.Unreadable }, FailRemoteUnreadable) })
        {
            TreeEntry[] protectedTree = [Folder, guard]; bool pc = side == Local;
            yield return Row("G5." + id, Start(pc ? protectedTree : [Folder], pc ? [Folder] : protectedTree),
                [Write(pc ? Remote : Local, ReplaceFolderWithFile, Replacement, true)], End(pc ? protectedTree : [Replacement], [],
                    pc ? [Replacement] : protectedTree, [N(D, FailKindDiffers), N(C, key)], EndState.Failing));
        }
        var link = Link("folder/link");
        yield return Row("G6.A30MappedLinkProtectsRemoteMove", Start([Folder, link], [Folder]), [S(Local, Move, D, "moved", settle: true)],
            End([Dir("moved"), link with { Path = "moved/link" }], [R(MoveRemote, D, "moved")], [Dir("moved")], [N("moved/link", FailSkipped)], EndState.Failing));
        foreach (var name in new[] { "$Recycle.Bin", "Recycle Bin" })
        {
            var bin = Dir(name); var pc = File(name + "/saved", "local saved"); var remote = File(name + "/saved", "remote saved");
            yield return Row("G6.Bin." + name, Start([bin, pc], [bin, remote]), [S(Local, Repair, settle: true)], End([bin, pc], [], [bin, remote]))
                with { RemovableVolumeOnly = name == "Recycle Bin" };
        }
    }

    private static IEnumerable<CaseRow> RecoveryEvents()
    {
        foreach (var (id, remove) in new[] { ("A39InUseHolderName", false), ("L110RetryInUseWrongSide", true), ("F-i.RestartWithOpenHold", false) })
        {
            var attempt = remove ? DeleteLocal : Download;
            yield return Row("G7." + id, Start([Old]), [S(Local, OpenInUse, I), remove ? S(Remote, Delete, I) : Write(Remote, Edit, New),
                new ExpectHeld(A, I, attempt, FailLocalInUse), new Restart(A, RestartKind.Clean), new ExpectHeld(A, I, attempt, FailLocalInUse),
                S(Local, CloseInUse, I), S(Local, Repair, settle: true)], End(remove ? [] : [New], [L(attempt, I)]));
        }
        yield return Row("G7.L61ChildInUseNoticeAfterParent", Start([Folder, Child]), [S(Local, OpenInUse, C), Write(Remote, Edit, EditedChild),
            new ExpectHeld(A, C, Download, FailLocalInUse), Write(Local, CreateFile, Old), S(Remote, Delete, D), S(Local, CloseInUse, C), S(Local, Repair, settle: true)],
            End([Old], [R(Upload, I), L(DeleteLocal, D)]));
        foreach (var id in new[] { "FailureNewAndRefreshed", "ClosedNotice.False" })
            yield return Row("G7." + id, Start([Old]), [S(Local, OpenInUse, I), S(Remote, Delete, I), new ExpectHeld(A, I, DeleteLocal, FailLocalInUse),
                new Restart(A, RestartKind.Clean), new ExpectHeld(A, I, DeleteLocal, FailLocalInUse), S(Local, CloseInUse, I), S(Local, Repair, settle: true)], End([], [L(DeleteLocal, I)]));
        foreach (var (id, move) in new[] { ("A42LostMoveReply", true), ("A42LostDeleteReplyOldNameReused", false) })
        {
            var moved = Old with { Path = "moved" }; var successor = File(I, "successor at original name");
            var fault = new Fault(move ? nameof(IRemoteWriter.MoveAsync) : nameof(IRemoteWriter.DeleteAsync), 0, 1, FaultKind.LostAfterWrite);
            yield return Row("G7." + id, Start([Old]), [new InjectFault(A, fault, OnFire: Write(Remote, CreateFile, successor)),
                move ? S(Local, Move, I, moved.Path, settle: true) : S(Local, Delete, I, settle: true)],
                End(move ? [moved, successor] : [successor], [move ? R(MoveRemote, I, moved.Path) : R(DeleteRemote, I), L(Download, I)]));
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
        var bin = Dir("Recycle Bin"); var saved = File("Recycle Bin/saved", "saved entry");
        yield return Two("G9.A50VolumeRootPairs", WorldKind.IdenticalRoots, [bin, saved], Pair(A, []), Pair(B, [], rules: Exclude(Local, I)),
            [Write(Local, CreateFile, Old, true)], End([bin, saved, Old], [R(Upload, I)], [Old]), End([bin, saved, Old], [], [], pair: B)) with { RemovableVolumeOnly = true };
        var tick = TimeSpan.FromTicks(1);
        yield return Row("RISK6.RemovableBinAndTrim", Start([Old]), [S(Remote, Delete, I, settle: true),
            new TrimBin(A, [new(File("expired", "old bin file"), -tick), new(Dir("boundary"), TimeSpan.Zero), new(File("recent", "new bin file"), tick)],
                ["boundary", "recent"], true)], End([], [L(DeleteLocal, I)])) with { RemovableVolumeOnly = true };
        foreach (var recovery in new[] { ReplaceRoot, RestoreRoot, AcceptRootsFirstSync })
        {
            var replace = S(Remote, ReplaceRoot, settle: true);
            yield return Row("RISK8." + recovery, Start([Old]), recovery == ReplaceRoot ? [replace] : [replace, S(Remote, recovery, settle: true)], recovery switch
            {
                ReplaceRoot => End([Old], [], [], state: EndState.Stopped, error: FailRootChanged),
                RestoreRoot => End([Old], []),
                _ => End([Old], [R(Upload, I)])
            });
        }
        foreach (var family in new[] { RandomFamily.FolderDeletes, RandomFamily.Exclusions, RandomFamily.FaultsAndRestarts, RandomFamily.Churn, RandomFamily.OverlappingPairs })
            yield return new(family.ToString(), WorldKind.Nested, new([root], [Pair(A, [root]), Pair(B, [])]), [],
                [End([], []), End([], [], pair: B)], Random: new(family, []));
    }
}
