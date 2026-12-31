using SyncShark.Core.Decide;
using static SyncShark.Core.Contracts.Op;
using static SyncShark.Core.Contracts.TextKey;

namespace SyncShark.Cases.Tests.Decide;

/// <summary>The one table of decision examples. Every expected answer is written here by hand; the checks hold the engine to it and the exporter ships it to the other platforms.</summary>
public static class DecideCases
{
    /// <summary>The modified time every example starts from.</summary>
    public static readonly DateTimeOffset Stamp = DateTimeOffset.UnixEpoch.AddDays(1);
    private static readonly LocalFacts Pc = new(false, 1, 3, Stamp.UtcTicks);
    private static readonly RemoteFacts Cloud = new(false, "id", "rev", "base", 3, Stamp.ToUnixTimeSeconds());
    private static readonly BaseFacts Saved = new(false, 1, 3, Stamp.UtcTicks, "id", "rev", "base", 3, Stamp.ToUnixTimeSeconds());
    /// <summary>A file that is the same on both sides and in its record.</summary>
    public static readonly ItemRow Synced = new("DIR/FILE", "Dir/File", "File", "File", Pc, Cloud, Saved, 0, null);

    /// <summary>The step for one item.</summary>
    public static IEnumerable<DecideCase> Decisions => Edits(Synced).Concat(OnlineOnly(Synced)).Concat(FoldersAndNames(Synced))
        .Concat(History(Input(Synced with { Remote = null, Base = null }) with { First = Whole(), IsDeletedName = true, Clock = (TimeSpan.Zero, TimeSpan.Zero) }))
        .Concat(Ranges()).Concat(RangeHistory()).Concat(OneSided());

    private static IEnumerable<DecideCase> Edits(ItemRow row)
    {
        var local = row.Local!;
        var remote = row.Remote!;
        yield return new("both gone", Input(row with { Local = null, Remote = null }), Record);
        yield return new("both gone, no base", Input(row with { Local = null, Remote = null, Base = null }), Record);
        yield return new("unchanged", Input(row), Record);
        yield return new("remote revision echo", Input(row with { Remote = remote with { Rev = "echo" } }), Record);
        var pcEdit = local with { Size = local.Size + 1 };
        var cloudEdit = remote with { Hash = "edited", Modified = remote.Modified + 1 };
        yield return new("pc edit", Input(row with { Local = pcEdit }), Upload);
        yield return new("cloud edit", Input(row with { Remote = cloudEdit }), Download);
        yield return new("pc deleted", Input(row with { Local = null }), DeleteRemote);
        yield return new("pc deleted, cloud edited", Input(row with { Local = null, Remote = cloudEdit }), Download);
        yield return new("pc deleted, remote id replaced", Input(row with { Local = null, Remote = remote with { Id = "replacement" } }), Download);
        yield return new("cloud deleted, pc edit", Input(row with { Local = pcEdit, Remote = null }), Upload);
        yield return new("cloud deleted, pc id replaced", Input(row with { Local = local with { FileId = 2 }, Remote = null }), Upload);
        var deletion = Input(row with { Remote = null });
        yield return new("cloud deleted needs hash", deletion, NeedHash);
        yield return new("cloud deleted hash edited", deletion with { LocalHash = "edited" }, Upload);
        yield return new("cloud deleted hash base", deletion with { LocalHash = "base" }, DeleteLocal);
        yield return new("cloud deleted no remote hash", deletion with { Row = deletion.Row with { Base = row.Base! with { RemoteHash = null } } }, DeleteLocal);
        var touched = Input(row with { Local = local with { MtimeTicks = local.MtimeTicks + 1 } });
        yield return new("touched needs hash", touched, NeedHash);
        yield return new("touched hash base", touched with { LocalHash = "base" }, Record);
        yield return new("touched hash edited", touched with { LocalHash = "edited" }, Upload);
        var missed = Input(row with { Base = row.Base! with { Missed = true } });
        yield return new("a missed file with its old size and time asks for its content", missed, NeedHash);
        yield return new("a missed file with its old size, time and content is unchanged", missed with { LocalHash = "base" }, Record);
        yield return new("a missed file with its old size and time and other content waits for a choice", missed with { LocalHash = "edited" }, Fail, FailChooseVersion);
        var again = touched with { First = Whole(FirstRunPolicy.DropboxWins) };
        yield return new("touched, dropbox wins, needs hash", again, NeedHash);
        yield return new("touched, dropbox wins, hash edited", again with { LocalHash = "edited" }, Upload);
        yield return new("touched, dropbox wins, hash equal", again with { LocalHash = remote.Hash }, Record);
        yield return new("unchanged, dropbox wins, hash edited", again with { Row = row, LocalHash = "edited" }, Upload);
        var copy = again with { First = Whole(FirstRunPolicy.LocalWins, OneSidePolicy.CopyOnly) };
        yield return new("touched, copy only, needs hash", copy, NeedHash);
        yield return new("touched, copy only, hash edited", copy with { LocalHash = "edited" }, Upload);
        yield return new("unchanged, copy only", copy with { Row = row }, Record);
        var unbased = Input(row with { Base = null });
        yield return new("no base needs hash", unbased, NeedHash);
        yield return new("no base hash base", unbased with { LocalHash = "base" }, Record);
        yield return new("no base in whole range", unbased with { First = Whole() }, Record);
        yield return new("no base, local wins, hash edited", unbased with { First = Whole(FirstRunPolicy.LocalWins), LocalHash = "edited" }, Upload);
        yield return new("no base, cloud deleted", unbased with { Row = unbased.Row with { Remote = null } }, Upload);
        yield return new("no base, pc deleted", unbased with { Row = unbased.Row with { Local = null } }, Download);
        var conflict = Input(row with { Local = pcEdit, Remote = cloudEdit });
        yield return new("conflict local wins", conflict with { First = Whole(FirstRunPolicy.LocalWins) }, Download, InfoNewestRemoteWon);
        yield return new("conflict pc newer", conflict with { Row = conflict.Row with { Remote = cloudEdit with { Modified = remote.Modified - 1 } } }, Upload, InfoNewestPcWon);
        yield return new("conflict tie", conflict with { Row = conflict.Row with { Remote = cloudEdit with { Modified = remote.Modified } } }, Download, InfoTieRemoteWon);
        yield return new("conflict at now", conflict with { Now = Stamp }, Download, InfoTieRemoteWon);
        yield return new("conflict pc time unset", conflict with { Row = conflict.Row with { Local = pcEdit with { MtimeTicks = DateTime.FromFileTimeUtc(0).Ticks } } }, Download, InfoTieRemoteWon);
        yield return new("both new, tie", conflict with { Row = conflict.Row with { Base = null, Remote = cloudEdit with { Modified = remote.Modified } } }, Download, InfoTieRemoteWon);
        // Dropbox's clock is ahead of this device's, or behind it: the difference is added to the PC time.
        DecideCase Clocks(string id, int offset, int rest, int remoteSeconds, DateTimeOffset now, Op op, TextKey note) =>
            new(id, conflict with { Clock = (TimeSpan.FromSeconds(offset), TimeSpan.FromSeconds(rest)), Now = now, Row = conflict.Row with { Remote = cloudEdit with { Modified = remote.Modified + remoteSeconds } } }, op, note);
        var later = Stamp.AddDays(1);
        yield return Clocks("conflict slow clock, pc newer", 68, 1, 30, later, Upload, InfoNewestPcWon);
        yield return Clocks("conflict fast clock, cloud newer", -67, 0, -30, later, Download, InfoNewestRemoteWon);
        yield return Clocks("conflict slow clock at now", 68, 1, 60, Stamp, Upload, InfoNewestPcWon);
        yield return Clocks("conflict slow clock, cloud after its now", 68, 1, 70, Stamp, Download, InfoTieRemoteWon);
        yield return Clocks("conflict fast clock, cloud after its now", -67, 0, 90, Stamp.AddSeconds(120), Download, InfoTieRemoteWon);
        var equalEdits = Input(row with { Local = pcEdit, Remote = cloudEdit with { Size = pcEdit.Size } });
        yield return new("equal edits need hash", equalEdits, NeedHash);
        yield return new("equal edits hash edited", equalEdits with { LocalHash = "edited" }, Record);
        var first = conflict with { First = Whole(), Row = conflict.Row with { Base = null } };
        yield return new("first conflict local wins", first with { First = Whole(FirstRunPolicy.LocalWins) }, Upload);
        yield return new("first conflict dropbox wins", first with { First = Whole(FirstRunPolicy.DropboxWins) }, Download);
        yield return new("cloud edit, dropbox wins", Input(row with { Remote = cloudEdit }) with { First = Whole(FirstRunPolicy.DropboxWins) }, Download);
    }

    private static IEnumerable<DecideCase> OnlineOnly(ItemRow row)
    {
        var local = row.Local!;
        var remote = row.Remote!;
        var wanted = Input(row) with { WantOnline = true };
        yield return new("online wanted, unchanged", wanted, Release);
        var touched = wanted with { Row = row with { Local = local with { MtimeTicks = local.MtimeTicks + 1 } } };
        yield return new("online touched needs hash", touched, NeedHash);
        yield return new("online touched hash base", touched with { LocalHash = remote.Hash }, Release);
        yield return new("online touched hash edited", touched with { LocalHash = "edited" }, Upload);
        yield return new("online local capital", wanted with { Row = row with { LocalName = "FILE" } }, RenameCaseRemote, Target: "Dir/FILE");
        foreach (var (changed, replacement) in new[] { ("id", remote with { Id = "replacement" }), ("rev", remote with { Rev = "next" }) })
        {
            var replaced = row with { Remote = replacement };
            yield return new($"online replaced {changed} record", wanted with { Row = replaced }, Record);
            yield return new($"online replaced {changed} release", wanted with { Row = replaced with { Base = row.Base! with { RemoteId = replacement.Id, RemoteRev = replacement.Rev } } }, Release);
        }
        var rebuilt = row with { Local = local with { Cloud = FileAttributes.Offline, FileId = local.FileId + 1, MtimeTicks = local.MtimeTicks + 1 } };
        var pointer = Input(rebuilt) with { WantOnline = true };
        yield return new("pointer needs hash", pointer, NeedHash);
        pointer = pointer with { LocalHash = remote.Hash };
        yield return new("pointer matching record", pointer, Record);
        yield return new("pointer not wanted", pointer with { WantOnline = false }, Download);
        var deleted = pointer with { Row = rebuilt with { Remote = null } };
        yield return new("pointer deleted needs hash", deleted with { LocalHash = null }, NeedHash);
        yield return new("pointer deleted", deleted, DeleteLocal);
        yield return new("pointer deleted not wanted", deleted with { WantOnline = false }, DeleteLocal);
        yield return new("pointer deleted cloud cleared", deleted with { Row = deleted.Row with { Local = rebuilt.Local! with { Cloud = default } } }, Upload);
        var edit = remote with { Hash = "edited", Rev = "next" };
        var incoming = pointer with { Row = rebuilt with { Remote = edit } };
        yield return new("pointer incoming online", incoming, PlaceOnline);
        yield return new("pointer incoming download", incoming with { WantOnline = false }, Download);
        // An online-only file is a version that Dropbox already has, so a tie takes nothing from the user.
        var pointerTie = pointer with { Row = rebuilt with { Remote = edit, Base = null } };
        yield return new("pointer tie online", pointerTie, PlaceOnline, InfoTieRemoteWon);
        yield return new("pointer tie download", pointerTie with { WantOnline = false }, Download, InfoTieRemoteWon);
        yield return new("online wanted cloud edited", wanted with { Row = row with { Remote = edit } }, Download);
        var arrival = wanted with { Row = row with { Local = null, Base = null } };
        yield return new("online arrival", arrival, PlaceOnline);
        yield return new("online arrival not wanted", arrival with { WantOnline = false }, Download);
        yield return new("cloud deleted no base", Input(row with { Remote = null, Base = null }), Upload);
    }

    private static IEnumerable<DecideCase> FoldersAndNames(ItemRow row)
    {
        // No reader gives a folder a time.
        var localFolder = row.Local! with { IsFolder = true, MtimeTicks = 0 };
        var remoteFolder = row.Remote! with { IsFolder = true };
        var savedFolder = row.Base! with { IsFolder = true };
        yield return new("pc folder record", Input(row with { Local = localFolder }), DeleteRemote);
        yield return new("cloud folder record", Input(row with { Remote = remoteFolder }), DeleteLocal);
        yield return new("pc folder saved", Input(row with { Local = localFolder, Base = savedFolder }), Download);
        yield return new("saved folder unchanged", Input(row with { Base = savedFolder }) with { LocalHash = "base" }, Record);
        yield return new("pc folder no base", Input(row with { Local = localFolder, Base = null }), Download, InfoTieRemoteWon);
        yield return new("pc folder without a time, fast clock", Input(row with { Local = localFolder, Base = null }) with { Clock = (TimeSpan.FromSeconds(-67), TimeSpan.Zero) }, Download, InfoTieRemoteWon);
        var first = Input(row with { Remote = remoteFolder, Base = null }) with { First = Whole() };
        yield return new("first cloud folder dropbox wins", first with { First = Whole(FirstRunPolicy.DropboxWins) }, DeleteLocal);
        yield return new("first cloud folder local wins", first with { First = Whole(FirstRunPolicy.LocalWins) }, DeleteRemote);
        yield return new("both folders", Input(row with { Local = localFolder, Remote = remoteFolder }), Record);
        yield return new("both folders remote name file", Input(row with { Local = localFolder, Remote = remoteFolder, RemoteName = "file", Base = null }), Record);
        yield return new("pc folder cloud gone", Input(row with { Local = localFolder, Remote = null, Base = savedFolder }), DeleteLocal);
        yield return new("cloud folder only", Input(row with { Local = null, Remote = remoteFolder, Base = null }), CreateLocalFolder);
        var composed = row with { Key = "DIR/CAFÉ", Path = "Dir/Café", LocalName = "Café", RemoteName = "Café" };
        yield return new("accented name", Input(composed), Record);
        yield return new("accented name, two spellings", Input(composed with { RemoteName = "Cafe\u0301" }), RenameCaseLocal, Target: "Dir/Cafe\u0301");
        yield return new("accented name, local capital", Input(composed with { LocalName = "CAFÉ" }), RenameCaseRemote, Target: "Dir/CAFÉ");
        yield return new("accented name, remote capital", Input(composed with { RemoteName = "CAFÉ" }), RenameCaseLocal, Target: "Dir/CAFÉ");
        yield return new("local capital", Input(row with { LocalName = "FILE" }), RenameCaseRemote, Target: "Dir/FILE");
        yield return new("remote capital", Input(row with { RemoteName = "file" }), RenameCaseLocal, Target: "Dir/file");
        yield return new("local capital with hop", Input(row with { LocalName = "FILE", RemoteName = "File.hop" }), RenameCaseRemote, Target: "Dir/FILE");
        yield return new("capitals differ", Input(row with { LocalName = "FILE", RemoteName = "file" }), Record, InfoCapitalsDiffer);
    }

    private static IEnumerable<DecideCase> History(DecideInput input)
    {
        yield return new("history needs deletion", input, NeedDeletion);
        var history = input with { Deletion = new(true, Stamp.AddSeconds(1), "base") };
        yield return new("history needs hash", history, NeedHash);
        var matching = history with { LocalHash = "base" };
        yield return new("history matching", matching, DeleteLocal);
        yield return new("history edited", matching with { LocalHash = "edited" }, Upload);
        yield return new("history outside range", matching with { First = null }, Upload);
        yield return new("history not deleted name", matching with { IsDeletedName = false }, Upload);
        yield return new("history future now", matching with { Now = Stamp.AddSeconds(-1) }, Upload);
        yield return new("history no clock", matching with { Clock = null }, Upload);
        yield return new("history uncertainty", matching with { Clock = (TimeSpan.Zero, TimeSpan.FromSeconds(1)) }, Upload);
        yield return new("history not deleted", matching with { Deletion = new(false, Stamp.AddSeconds(1), "base") }, Upload);
        yield return new("history refused", matching with { LocalHash = null, Deletion = new(true, null, null) }, Upload, InfoHistoryUnread);
        yield return new("history missing time", matching with { Deletion = new(true, null, "base") }, Upload);
        yield return new("history missing hash", matching with { Deletion = new(true, Stamp.AddSeconds(1), null) }, Upload);
        var folder = input.Row with { Local = input.Row.Local! with { IsFolder = true } };
        yield return new("history folder", input with { Row = folder }, DeleteLocal);
        yield return new("history folder kept", input with { Row = folder with { LastError = nameof(TextKey.InfoFolderKept) } }, CreateRemoteFolder);
        yield return new("history folder kept child", input with { Row = folder with { LastError = $"{nameof(TextKey.InfoFolderKept)}\tchild" } }, CreateRemoteFolder);
    }

    // A pending first sync or Sync again: who wins decides what the scan found different, the one-side choice decides what only one side has.
    private static IEnumerable<DecideCase> Ranges()
    {
        var newer = Cloud with { Hash = "other", Size = 4, Modified = Stamp.AddHours(1).ToUnixTimeSeconds() };
        var pcFolder = Pc with { IsFolder = true, Size = 0, MtimeTicks = 0 };
        // What a first sync takes for the same unread are the times as they stand, whatever the clocks show.
        var slow = In(RangeRow(Pc, Cloud), Whole()) with { Clock = (TimeSpan.FromSeconds(68), TimeSpan.FromSeconds(1)) };
        yield return new("same size and second, slow clock", slow, Record);
        yield return new("same size, later by the slow clock", slow with { Row = RangeRow(Pc, Cloud with { Modified = Cloud.Modified + 68 }) }, NeedHash);
        var cloudFolder = Cloud with { IsFolder = true, Rev = null, Hash = null };
        foreach (var differs in Enum.GetValues<FirstRunPolicy>())
        foreach (var oneSide in new[] { OneSidePolicy.KeepEverything, OneSidePolicy.RespectDeletes, OneSidePolicy.MatchExactly })
        {
            if (differs == FirstRunPolicy.NewestWins && oneSide == OneSidePolicy.MatchExactly) continue;
            var range = new FirstSyncRange("Dir", differs, oneSide);
            var tag = $"{differs}+{oneSide}";
            bool newest = differs == FirstRunPolicy.NewestWins, pcWins = differs == FirstRunPolicy.LocalWins, cloudWins = differs == FirstRunPolicy.DropboxWins;
            bool pcOnlyGoes = cloudWins && oneSide == OneSidePolicy.MatchExactly, cloudOnlyGoes = pcWins && oneSide == OneSidePolicy.MatchExactly;
            yield return new(tag + " both gone", In(RangeRow(null, null), range), Record);
            yield return new(tag + " same size and second", In(RangeRow(Pc, Cloud), range), Record);
            yield return new(tag + " differing file", In(RangeRow(Pc, newer), range), pcWins ? Upload : Download, newest ? InfoNewestRemoteWon : null);
            var sameSecond = newer with { Modified = Cloud.Modified };
            yield return new(tag + " both edited, same second", In(RangeRow(Pc with { Size = 9 }, sameSecond, Saved), range), Download, InfoTieRemoteWon);
            yield return new(tag + " cloud edit, same second", In(RangeRow(Pc, sameSecond, Saved), range), Download);
            yield return new(tag + " differing file, same second", In(RangeRow(Pc, sameSecond), range), pcWins ? Upload : Download, newest ? InfoTieRemoteWon : null);
            // A folder has no time on either side, so the newest cannot be told and Dropbox's item stays.
            yield return new(tag + " pc file cloud folder", In(RangeRow(Pc, cloudFolder), range), pcWins ? DeleteRemote : DeleteLocal, newest ? InfoTieRemoteWon : null);
            yield return new(tag + " pc folder cloud file", In(RangeRow(pcFolder, newer), range), pcWins ? DeleteRemote : Download, newest ? InfoTieRemoteWon : null);
            yield return new(tag + " pc only", In(RangeRow(Pc, null), range), pcOnlyGoes ? DeleteLocal : Upload);
            yield return new(tag + " cloud only", In(RangeRow(null, Cloud), range), cloudOnlyGoes ? DeleteRemote : Download);
            yield return new(tag + " pc folder only", In(RangeRow(pcFolder, null), range), pcOnlyGoes ? DeleteLocal : CreateRemoteFolder);
            yield return new(tag + " cloud folder only", In(RangeRow(null, cloudFolder), range), cloudOnlyGoes ? DeleteRemote : CreateLocalFolder);
            // Recorded items follow their record, whatever the choices are.
            yield return new(tag + " unchanged survivor", In(RangeRow(Pc, null, Saved), range) with { LocalHash = Saved.RemoteHash }, DeleteLocal);
            yield return new(tag + " changed survivor", In(RangeRow(Pc with { Size = 9 }, null, Saved), range), Upload);
            yield return new(tag + " one-side edit", In(RangeRow(Pc with { Size = 9 }, Cloud, Saved), range), Upload);
        }
    }

    // Respect deletes: a deletion counts only when it is later than the PC file and, for a folder, later than the moment the folder stopped syncing.
    private static IEnumerable<DecideCase> RangeHistory()
    {
        var deletedAt = Stamp.AddHours(2);
        DecideInput With(string path, DateTimeOffset? since, DateTimeOffset deleted, OneSidePolicy oneSide = OneSidePolicy.RespectDeletes) =>
            In(RangeRow(Pc, null), new(path, FirstRunPolicy.NewestWins, oneSide, since)) with
                { IsDeletedName = true, LocalHash = "base", Deletion = new(true, deleted, "base"), Clock = (TimeSpan.Zero, TimeSpan.Zero) };
        yield return new("history whole pair after", With("", null, deletedAt), DeleteLocal);
        yield return new("history before pc time", With("", null, Stamp.AddHours(-1)), Upload);
        yield return new("history after since", With("Dir", Stamp.AddHours(1), deletedAt), DeleteLocal);
        yield return new("history before since", With("Dir", Stamp.AddHours(3), deletedAt), Upload);
        yield return new("history folder without since", With("Dir", null, deletedAt), Upload);
        yield return new("history keep everything", With("", null, deletedAt, OneSidePolicy.KeepEverything), Upload);
        var folder = In(RangeRow(Pc with { IsFolder = true }, null), new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes)) with { IsDeletedName = true };
        yield return new("history whole-pair folder", folder, DeleteLocal);
        yield return new("history folder range", folder with { First = new("Dir", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, Stamp) }, CreateRemoteFolder);
    }

    // Sync again of a folder kept on one side: copy into empty places, record an equal copy, keep both copies otherwise.
    private static IEnumerable<DecideCase> OneSided()
    {
        var fromDropbox = new FirstSyncRange("Dir", FirstRunPolicy.DropboxWins, OneSidePolicy.CopyOnly);
        var fromPc = new FirstSyncRange("Dir", FirstRunPolicy.LocalWins, OneSidePolicy.CopyOnly);
        yield return new("copyonly kept dropbox", In(RangeRow(null, Cloud), fromDropbox), Download);
        yield return new("copyonly kept pc", In(RangeRow(Pc, null), fromPc), Upload);
        yield return new("copyonly wrong side", In(RangeRow(Pc, null), fromDropbox), Fail, FailBothCopiesKept);
        yield return new("copyonly different", In(RangeRow(Pc, Cloud with { Hash = "other", Size = 4 }), fromDropbox), Fail, FailBothCopiesKept);
        yield return new("copyonly file folder", In(RangeRow(Pc with { IsFolder = true }, Cloud), fromDropbox), Fail, FailBothCopiesKept);
        yield return new("copyonly restart record", In(RangeRow(Pc, Cloud, Saved), fromDropbox), Record);
        yield return new("copyonly needs hash", In(RangeRow(Pc with { MtimeTicks = Stamp.AddMinutes(5).UtcTicks }, Cloud), fromDropbox), NeedHash);
        // Copied back already: a later change is an ordinary one, whichever side was kept.
        foreach (var range in new[] { fromDropbox, fromPc })
        {
            var tag = $"copyonly {range.Differs} copied back, ";
            yield return new(tag + "pc edit", In(RangeRow(Pc with { Size = 9 }, Cloud, Saved), range), Upload);
            yield return new(tag + "cloud edit", In(RangeRow(Pc, Cloud with { Hash = "other", Size = 4 }, Saved), range), Download);
            yield return new(tag + "pc deleted", In(RangeRow(null, Cloud, Saved), range), DeleteRemote);
            yield return new(tag + "cloud deleted", In(RangeRow(Pc, null, Saved), range) with { LocalHash = Saved.RemoteHash }, DeleteLocal);
        }
        yield return new("outside range edit", In(RangeRow(Pc with { Size = 9 }, Cloud with { Hash = "e" }, Saved), null), Download, InfoTieRemoteWon);
    }

    /// <summary>Whether a matched move is made on the other side too.</summary>
    public static IEnumerable<MoveCase> Moves()
    {
        foreach (var movedOn in new[] { Side.Local, Side.Remote })
        {
            var local = movedOn == Side.Local;
            var source = Synced with { Local = local ? null : Pc, Remote = local ? Cloud : null };
            var to = Synced with { Key = "NEW", Path = "new", Local = local ? Pc : null, Remote = local ? null : Cloud, Base = null };
            var changed = local ? source with { Remote = Cloud with { Hash = "different" } } : source with { Local = Pc with { Size = Pc.Size + 1 } };
            string Because(TextKey note) => $"{note}\t{source.Path}";
            yield return new($"move {movedOn}", source, to, movedOn, false, new(local ? MoveRemote : MoveLocal, source, to.Path, Other: to), null);
            yield return new($"occupied {movedOn}", source, to with { Local = Pc, Remote = Cloud }, movedOn, false, null, null);
            yield return new($"edited {movedOn}", changed, to, movedOn, false, null, Because(InfoMoveEdited));
            yield return new($"twice {movedOn}", source, to, movedOn, true, null, Because(InfoMovedTwice));
            yield return new($"deleted {movedOn}", source with { Local = null, Remote = null }, to, movedOn, false, null, Because(InfoMoveDeleted));
        }
    }

    /// <summary>The comparisons of times.</summary>
    public static IEnumerable<TimeCase> Times()
    {
        DateTimeOffset t = Stamp, now = t.AddSeconds(1), epoch = new(DateTime.FromFileTimeUtc(0));
        TimeCase Compare(string id, DateTimeOffset left, DateTimeOffset right, TimeOrder expected) =>
            new(id, nameof(TimeRules.Compare), [("left", left), ("right", right), ("compared_at", now)], () => TimeRules.Compare(left, right, now), expected);
        yield return Compare("whole seconds tie", t, t.AddTicks(1), TimeOrder.Equal);
        yield return Compare("left newer", now, t, TimeOrder.LeftNewer);
        yield return Compare("right newer", t, now, TimeOrder.RightNewer);
        yield return Compare("future unreliable", now.AddTicks(1), t, TimeOrder.Unreliable);
        TimeCase Unreliable(string id, DateTimeOffset time, bool expected) =>
            new(id, nameof(TimeRules.Unreliable), [("time", time), ("compared_at", now)], () => TimeRules.Unreliable(time, now), expected);
        yield return Unreliable("epoch is unreliable", epoch, true);
        yield return Unreliable("after epoch is reliable", epoch.AddTicks(1), false);
        yield return new("same whole second", nameof(TimeRules.SameSecond), [("left", t), ("right", t.AddTicks(1))], () => TimeRules.SameSecond(t, t.AddTicks(1)), true);
        yield return new("seconds of a time", nameof(TimeRules.Seconds), [("time", t)], () => TimeRules.Seconds(t), 24L * 60 * 60);
        TimeCase Deleted(string id, DateTimeOffset deleted, (TimeSpan Offset, TimeSpan Uncertainty)? clock, bool expected) =>
            new(id, nameof(TimeRules.DefinitelyDeletedLater), [("local_modified", t), ("server_deleted", deleted), ("clock", clock)],
                () => TimeRules.DefinitelyDeletedLater(t, deleted, clock), expected);
        yield return Deleted("unknown clock", now, null, false);
        var clock = (Offset: TimeSpan.FromSeconds(1), Uncertainty: TimeSpan.FromSeconds(1));
        var edge = t + clock.Offset + clock.Uncertainty;
        yield return Deleted("uncertainty endpoint", edge, clock, false);
        yield return Deleted("beyond uncertainty", edge.AddTicks(1), clock, true);
    }

    private static ItemRow RangeRow(LocalFacts? local, RemoteFacts? remote, BaseFacts? saved = null) =>
        new("dir/file", "Dir/File", local is null ? null : "File", remote is null ? null : "File", local, remote, saved, 0, null);
    private static FirstSyncRange Whole(FirstRunPolicy differs = FirstRunPolicy.NewestWins, OneSidePolicy oneSide = OneSidePolicy.RespectDeletes) => new("", differs, oneSide);
    private static DecideInput Input(ItemRow row) => In(row, null);
    private static DecideInput In(ItemRow row, FirstSyncRange? range) => new(row, range, Stamp.AddDays(1), null, false, null, null, ".hop");
}
