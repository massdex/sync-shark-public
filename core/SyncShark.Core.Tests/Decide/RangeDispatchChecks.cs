using SyncShark.Core.Decide;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Decide;

/// <summary>Dispatch by precedence for rows owned by a pending range.</summary>
internal static class RangeDispatchChecks
{
    private static readonly DateTimeOffset Stamp = DecideChecks.Stamp;
    private static readonly LocalFacts PcFile = new(false, 1, 3, Stamp.UtcTicks);
    private static readonly RemoteFacts CloudFile = new(false, "id", "rev", "hash", 3, Stamp.ToUnixTimeSeconds());
    private static readonly BaseFacts Saved = new(false, 1, 3, Stamp.UtcTicks, "id", "rev", "hash", 3, Stamp.ToUnixTimeSeconds());
    private static ItemRow Row(LocalFacts? l, RemoteFacts? r, BaseFacts? b = null) => new("dir/file", "Dir/File", l == null ? null : "File", r == null ? null : "File", l, r, b, 0, null);
    private static DecideInput In(ItemRow row, FirstSyncRange? range) => new(row, range, Stamp.AddDays(1), null, false, null, (TimeSpan.Zero, TimeSpan.Zero), ".hop");
    private static FirstSyncRange R(FirstRunPolicy a, OneSidePolicy b, string path = "Dir", DateTimeOffset? since = null) => new(path, a, b, since);
    private static void Expect(DecideInput input, Op op, string why)
    {
        var step = Decider.For(input);
        Check.Require(step.Op == op, $"{why}: expected {op}, got {step.Op}");
    }

    public static Task Run()
    {
        var keep = OneSidePolicy.KeepEverything; var respect = OneSidePolicy.RespectDeletes; var match = OneSidePolicy.MatchExactly;
        var newer = CloudFile with { Hash = "other", Size = 4, Modified = Stamp.AddHours(1).ToUnixTimeSeconds() };
        var pcFolder = PcFile with { IsFolder = true, Size = 0 }; var cloudFolder = CloudFile with { IsFolder = true, Rev = null, Hash = null };
        foreach (var a in Enum.GetValues<FirstRunPolicy>())
            foreach (var b in new[] { keep, respect, match })
            {
                if (a == FirstRunPolicy.NewestWins && b == match) continue;
                var range = R(a, b); var cell = $"{a}+{b}";
                Expect(In(Row(null, null), range), Op.Record, cell + " line 1");
                Expect(In(Row(PcFile, CloudFile), range), Op.Record, cell + " C1 same size and second");
                // C2: A decides; Newest picks the newer Dropbox file.
                Expect(In(Row(PcFile, newer), range), a == FirstRunPolicy.LocalWins ? Op.Upload : Op.Download, cell + " C2");
                // C3 tree conflict: PC file vs Dropbox folder, Newest = PC wins (Dropbox folders carry no time).
                Expect(In(Row(PcFile, cloudFolder), range), a == FirstRunPolicy.DropboxWins ? Op.DeleteLocal : Op.DeleteRemote, cell + " C3 PC file");
                Expect(In(Row(pcFolder, newer), range), a == FirstRunPolicy.LocalWins ? Op.DeleteRemote : Op.Download, cell + " C3 PC folder");
                // C4 / C9: one side only, no record.
                var pcOnly = b == match && a == FirstRunPolicy.DropboxWins ? Op.DeleteLocal : Op.Upload;
                var cloudOnly = b == match && a == FirstRunPolicy.LocalWins ? Op.DeleteRemote : Op.Download;
                Expect(In(Row(PcFile, null), range), pcOnly, cell + " C4 PC only");
                Expect(In(Row(null, CloudFile), range), cloudOnly, cell + " C4 Dropbox only");
                Expect(In(Row(pcFolder, null), range), b == match && a == FirstRunPolicy.DropboxWins ? Op.DeleteLocal : Op.CreateRemoteFolder, cell + " C9 PC folder");
                Expect(In(Row(null, cloudFolder), range), b == match && a == FirstRunPolicy.LocalWins ? Op.DeleteRemote : Op.CreateLocalFolder, cell + " C9 Dropbox folder");
                // Lines 3 and 4: recorded rows under every B.
                Expect(In(Row(PcFile, null, Saved), range) with { LocalHash = "hash" }, Op.DeleteLocal, cell + " line 3 unchanged survivor");
                Expect(In(Row(PcFile with { Size = 9 }, null, Saved), range), Op.Upload, cell + " line 3 changed survivor copied back");
                Expect(In(Row(PcFile with { Size = 9 }, CloudFile, Saved), range), a == FirstRunPolicy.DropboxWins ? Op.Download : Op.Upload, cell + " line 4 one-side edit decided by A");
            }
        CheckHistory();
        CheckCopyOnly();
        CheckOutsideRange();
        return Task.CompletedTask;
    }

    // Respect deletes: a deletion counts only when later than the PC file and, for a range with Since, later than Since; Keep never lists history.
    private static void CheckHistory()
    {
        var deletedAt = Stamp.AddHours(2);
        var pc = Row(PcFile, null);
        DecideInput With(FirstSyncRange range, DateTimeOffset deleted) => In(pc, range) with { IsDeletedName = true, LocalHash = "hash", Deletion = new(true, deleted, "hash") };
        Expect(With(R(FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, "", null), deletedAt), Op.DeleteLocal, "whole pair: deletion after the PC time applies");
        Expect(With(R(FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, "", null), Stamp.AddHours(-1)), Op.Upload, "deletion before the PC time is copied");
        Expect(With(R(FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, "Dir", Stamp.AddHours(1)), deletedAt), Op.DeleteLocal, "deletion after Since applies");
        Expect(With(R(FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, "Dir", Stamp.AddHours(3)), deletedAt), Op.Upload, "deletion before Since (own removal) is copied back");
        Expect(With(R(FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, "Dir", null), deletedAt), Op.Upload, "a folder range without Since never uses history");
        Expect(With(R(FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything, "", null), deletedAt), Op.Upload, "Keep everything ignores a tombstone");
        var folder = In(Row(PcFile with { IsFolder = true }, null), R(FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, "", null)) with { IsDeletedName = true };
        Expect(folder, Op.DeleteLocal, "recycles a deleted-name PC folder in a whole-pair first sync");
        Expect(folder with { First = R(FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, "Dir", Stamp) }, Op.CreateRemoteFolder, "is whole-pair only");
    }

    // One-sided Sync again: copy into empty places, record an equal copy, keep both copies otherwise.
    private static void CheckCopyOnly()
    {
        var fromDropbox = R(FirstRunPolicy.DropboxWins, OneSidePolicy.CopyOnly); var fromPc = R(FirstRunPolicy.LocalWins, OneSidePolicy.CopyOnly);
        Expect(In(Row(null, CloudFile), fromDropbox), Op.Download, "kept Dropbox copied to the PC");
        Expect(In(Row(PcFile, null), fromPc), Op.Upload, "kept PC copied to Dropbox");
        Expect(In(Row(PcFile, null), fromDropbox), Op.Fail, "something on the emptied side only stays");
        Expect(In(Row(PcFile, CloudFile with { Hash = "other", Size = 4 }), fromDropbox), Op.Fail, "a different same-path file keeps both");
        Expect(In(Row(PcFile with { IsFolder = true }, CloudFile), fromDropbox), Op.Fail, "file against folder keeps both");
        Expect(In(Row(PcFile, CloudFile, Saved), fromDropbox), Op.Record, "restart after a copy records it as equal, not a conflict");
        Expect(In(Row(PcFile with { MtimeTicks = Stamp.AddMinutes(5).UtcTicks }, CloudFile), fromDropbox), Op.NeedHash, "equal size, other time: hash decides");
        Check.Require(Decider.For(In(Row(PcFile, null), fromDropbox)).Note == nameof(TextKey.FailBothCopiesKept), "kept-both failure notice");
    }

    private static void CheckOutsideRange()
    {
        Expect(In(Row(PcFile with { Size = 9 }, CloudFile with { Hash = "e" }, Saved), null), Op.Upload, "outside a range a one-side edit wins as before");
        var settings = SettingsParser.Load();
        string? reason = null;
        try { FolderStatePlan.Choices("newest", "match", settings); } catch (ArgumentException e) { reason = e.Message; }
        Check.Require(reason == Text.Get(TextKey.MatchNeedsWinner), "Newest wins with Match exactly must be rejected with its readable reason");
        Check.Require(FolderStatePlan.Choices(null, null, settings) == (FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), "app default is Newest wins with Respect deletes");
        Check.Require(FolderStatePlan.Choices("pc", null, settings) == (FirstRunPolicy.LocalWins, OneSidePolicy.RespectDeletes), "omitted one-side choice uses the app default");
        Check.Require(FolderStatePlan.Choices("dropbox", "keep", settings) == (FirstRunPolicy.DropboxWins, OneSidePolicy.KeepEverything), "explicit Dropbox and Keep choices");
        foreach (var (differs, oneSide) in new (string?, string?)[] { ("bogus", null), (null, "bogus") })
        {
            try { FolderStatePlan.Choices(differs, oneSide, settings); }
            catch (ArgumentException) { continue; }
            throw new InvalidOperationException("Unknown first-sync choice was accepted");
        }
    }
}
