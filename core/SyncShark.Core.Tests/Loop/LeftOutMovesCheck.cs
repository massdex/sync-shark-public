namespace SyncShark.Core.Tests.Loop;

/// <summary>Two left-out folders change their names in one write: both stay left out, whichever exclusion is stored first. A file that changes its
/// name takes nothing along of what is left out in a folder of its old name on the other side.</summary>
internal static class LeftOutMovesCheck
{
    public static Task Run() => Check.All([.. new Func<Task>[] { NameTakenOver, NamesSwapped, NameTakenOverStillInDropbox,
        SavedInDropbox, SyncedFileTakesName, FolderAboveMoves, LaterReplacement }.Select(check => new Check(check.Method.Name, check)),
        new("Scanned save", () => SavedOnPc(scan: true, backup: true, unread: false)),
        new("Temporary file", () => SavedOnPc(scan: false, backup: true, unread: false)),
        new("Backup already gone", () => SavedOnPc(scan: false, backup: false, unread: false)),
        new("Unread replacement", () => SavedOnPc(scan: false, backup: true, unread: true)),
        .. new[] { Side.Local, Side.Remote }.SelectMany(side => new Check[] { new($"{nameof(LeftOutItemStays)} {side}", () => LeftOutItemStays(side)), new($"{nameof(NewNameIsFree)} {side}", () => NewNameIsFree(side)) })]);

    // The temporary name is never observed. Each save gives the backup the previous file's number.
    private static async Task SavedOnPc(bool scan, bool backup, bool unread)
    {
        await using var f = await SyncedPair.Synced();
        await OldNameOfLeftOutCheck.LeaveOut(f, "X", folder: false);
        byte previous = 7;
        foreach (byte next in new byte[] { 2, 3 })
        {
            var old = f.Row("X")!.Local!.FileId;
            File.WriteAllBytes(f.At("draft"), [next]);
            File.Move(f.At("X"), f.At("B"), overwrite: true);
            File.Move(f.At("draft"), f.At("X"));
            if (!backup) File.Delete(f.At("B"));
            if (scan) await UnreadIdentityCheck.Listed(f);
            else await f.Observe(unread ? new LocalSeen("X", LocalFacts.Unread(false)) : f.Seen("X"), f.Seen("B"));
            if (unread)
            {
                Check.Require(f.Row("X") is { Local.Size: -1, LastError: null } && OldNameOfLeftOutCheck.Rules(f) is ["B", "X"], "The unread replacement was exposed");
                await f.Observe(f.Seen("X"));
            }
            await f.Turns(); await f.RequireSent([]);
            var rules = OldNameOfLeftOutCheck.Rules(f); var current = f.Seen("X").Facts!.FileId;
            Check.Require((backup ? rules is ["B", "X"] : rules is ["X"]) && f.Row("X")?.Local?.FileId == current &&
                current != old && OnPc(f, "X") is [var value] && value == next && await f.InDropbox("X") == null && await f.InDropbox("B") == null,
                "The replacement did not stay on the PC alone");
            if (backup) Check.Require(f.Row("B")?.Local?.FileId == old && OnPc(f, "B") is [var saved] && saved == previous, "The backup did not follow the last save");
            previous = next;
        }
    }

    private static async Task SavedInDropbox()
    {
        await using var f = await SyncedPair.Synced();
        f.cloud.User.Create("/Parent/X", [1]);
        await f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { Exclusions = [new("X", Kept.Remote)] }, default);
        await f.ObserveDropbox();
        f.cloud.User.Move("/Parent/X", "/Parent/B"); f.cloud.User.Create("/Parent/X", [2]);
        await f.ObserveDropbox(); await f.Turns(); await f.RequireSent([]);
        Check.Require(OldNameOfLeftOutCheck.Rules(f) is ["B", "X"] && f.db.Pairs.Find(f.pair.Id)!.Rules.Exclusions.All(e => e.Kept == Kept.Remote) &&
            await InDropbox(f, "B") is [1] && await InDropbox(f, "X") is [2] && !Path.Exists(f.At("B")) && !Path.Exists(f.At("X")), "The Dropbox save lost its one-sided choice");
    }

    private static async Task SyncedFileTakesName()
    {
        await using var f = await SyncedPair.Synced("Y");
        var before = await f.InDropbox("Y");
        File.WriteAllBytes(f.At("X"), [7]);
        await f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { Exclusions = [new("X", Kept.Local)] }, default);
        await f.Observe(f.Seen("X"));
        File.Move(f.At("X"), f.At("B")); File.Move(f.At("Y"), f.At("X"));
        await f.Observe(f.Seen("Y"), f.Seen("X"), f.Seen("B")); await f.Turns();
        await f.RequireSent(["DeleteRemote Y"]);
        Check.Require(OldNameOfLeftOutCheck.Rules(f) is ["B", "X"] && f.db.Pairs.Find(f.pair.Id)!.Rules.Exclusions.All(e => e.Kept == Kept.Local) &&
            OnPc(f, "B") is [7] && OnPc(f, "X") is [1] && await f.InDropbox("Y") == null &&
            await f.cloud.LastDeletionAsync("/Parent/Y", default) is { IsDeleted: true, LastHash: { } hash } && hash == before!.Hash, "The renamed file did not stay on the PC and in Dropbox history");
    }

    private static async Task FolderAboveMoves()
    {
        await using var f = await SyncedPair.Synced();
        Directory.CreateDirectory(f.At("R")); await f.Observe(f.Seen("R"));
        await OldNameOfLeftOutCheck.LeaveOut(f, "R/x", folder: false);
        Directory.Move(f.At("R"), f.At("T")); File.Move(f.At("T/x"), f.At("B"));
        Directory.CreateDirectory(f.At("R")); File.WriteAllBytes(f.At("R/x"), [2]); File.WriteAllBytes(f.At("T/x"), [3]);
        await f.Observe(f.Seen("R"), f.Seen("T"), f.Seen("R/x"), f.Seen("T/x"), f.Seen("B")); await f.Turns();
        Check.Require(OldNameOfLeftOutCheck.Rules(f) is ["B", "R/x"] && OnPc(f, "B") is [7] && OnPc(f, "R/x") is [2] &&
            await f.InDropbox("B") == null && await f.InDropbox("R/x") == null && await InDropbox(f, "T/x") is [3], "The file's rule went with the folder too, or exposed a version");
    }

    // Separate reads are indistinguishable from a rename followed by an unrelated file.
    private static async Task LaterReplacement()
    {
        await using var f = await SyncedPair.Synced();
        await OldNameOfLeftOutCheck.LeaveOut(f, "X", folder: false);
        File.Move(f.At("X"), f.At("B")); await f.Observe(f.Seen("X"), f.Seen("B"));
        File.WriteAllBytes(f.At("X"), [2]); await f.Observe(f.Seen("X")); await f.Turns();
        await f.RequireSent(["Upload X"]);
        Check.Require(OldNameOfLeftOutCheck.Rules(f) is ["B"] && OnPc(f, "B") is [7] && await InDropbox(f, "X") is [2], "A later file did not sync by itself");
    }

    // B gets the name C, and A gets the name B.
    private static void TakeOver(SyncedPair f) { Directory.Move(f.At("B"), f.At("C")); Directory.Move(f.At("A"), f.At("B")); }

    private static Task NameTakenOver() => Moved(false, TakeOver);

    // A and B change names.
    private static Task NamesSwapped() => Moved(false, f =>
    {
        Directory.Move(f.At("B"), f.pc.At("aside")); Directory.Move(f.At("A"), f.At("B")); Directory.Move(f.pc.At("aside"), f.At("A"));
    });

    // As the first, but Dropbox still holds the old B: the name B stays left out for it as well.
    private static Task NameTakenOverStillInDropbox() => Moved(true, TakeOver);

    private static async Task Moved(bool synced, Action<SyncedPair> rename)
    {
        foreach (var rules in new string[][] { ["A", "B"], ["B", "A"] })
        {
            await using var f = await SyncedPair.Synced(synced ? ["B/f"] : []);
            foreach (var folder in rules) { Directory.CreateDirectory(f.At(folder)); File.WriteAllBytes(f.At(folder + "/f"), [1]); }
            await f.Exclude(rules);
            await f.Observe(f.Seen("A"), f.Seen("B"));
            rename(f);
            await f.Observe(f.Seen("A"), f.Seen("B"), f.Seen("C"));
            await f.Observe(f.Seen("A/f"), f.Seen("B/f"), f.Seen("C/f"));
            await f.Turns();
            await f.RequireSent([], synced ? ["B/f"] : []);
        }
    }

    private const string LeftOut = "A/private.txt";

    // An edit of the left-out item, made after the file has its new name on both sides, does not reach the other side.
    private static async Task LeftOutItemStays(Side side)
    {
        await using var f = await SyncedPair.Synced();
        await FileRenamed(f, side);
        byte[] edited = [7, 7, 7];
        if (side == Side.Local) { f.cloud.User.Edit("/Parent/" + LeftOut, edited); await f.ObserveDropbox(); }
        else { File.WriteAllBytes(f.At(LeftOut), edited); await f.Observe(f.Seen(LeftOut)); }
        await f.Turns();
        var (kept, other) = side == Side.Local ? (await InDropbox(f, LeftOut), OnPc(f, LeftOut)) : (OnPc(f, LeftOut), await InDropbox(f, LeftOut));
        Check.Require(kept?.SequenceEqual(edited) == true && other == null, $"The left-out item was changed or reached the other side: {string.Join(", ", f.sent)}");
    }

    // Another folder takes the new name of the file; what has the name of the left-out item in it syncs.
    private static async Task NewNameIsFree(Side side)
    {
        await using var f = await SyncedPair.Synced();
        await FileRenamed(f, side);
        var file = f.Row("B")!;
        File.Delete(f.At("B"));
        await f.Observe(f.Seen("B"));
        await f.Turns();
        byte[] made = [5, 5];
        Directory.CreateDirectory(f.At("B")); File.WriteAllBytes(f.At("B/private.txt"), made);
        await f.Observe(f.Seen("B"), f.Seen("B/private.txt"));
        await f.Turns();
        Check.Require(f.Row("B") is { Local: { IsFolder: true } pc, Remote: { IsFolder: true } cloud } && pc.FileId != file.Local!.FileId && cloud.Id != file.Remote!.Id, "Setup: B is not another item on both sides");
        Check.Require(OnPc(f, "B/private.txt")?.SequenceEqual(made) == true && (await InDropbox(f, "B/private.txt"))?.SequenceEqual(made) == true,
            $"The file in the other folder did not sync: {string.Join(", ", f.sent)}");
    }

    // The file A is on the given side; the other side has a folder A with the left-out item, which no observation has named yet. The file becomes B.
    private static async Task FileRenamed(SyncedPair f, Side side)
    {
        await f.Exclude(LeftOut);
        if (side == Side.Local)
        {
            File.WriteAllBytes(f.At("A"), [2]);
            f.cloud.User.CreateFolder("/Parent/A"); f.cloud.User.Create("/Parent/" + LeftOut, [1]);
        }
        else
        {
            Directory.CreateDirectory(f.At("A")); File.WriteAllBytes(f.At(LeftOut), [1]);
            f.cloud.User.Create("/Parent/A", [2]);
        }
        await f.Observe(f.Seen("A"));
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [new("A", await f.InDropbox("A"))], null, default);
        Check.Require(f.Row("A") is { Local: { } pc, Remote: { } cloud } && pc.IsFolder == (side == Side.Remote) && cloud.IsFolder == (side == Side.Local) && f.Row(LeftOut) == null,
            "Setup: a side of A is not as meant, or the left-out item is recorded already");
        if (side == Side.Local) { File.Move(f.At("A"), f.At("B")); await f.Observe(f.Seen("A"), f.Seen("B")); }
        else { f.cloud.User.Move("/Parent/A", "/Parent/B"); await f.ObserveDropbox(); }
        await f.Turns();
        Check.Require(OnPc(f, "B") is [2] && await InDropbox(f, "B") is [2] && Directory.Exists(f.At("A")) && await f.InDropbox("A") is { IsFolder: true }, "The renamed file or the folder is not on both sides");
    }

    private static byte[]? OnPc(SyncedPair f, string path) => File.Exists(f.At(path)) ? File.ReadAllBytes(f.At(path)) : null;

    private static async Task<byte[]?> InDropbox(SyncedPair f, string path)
    {
        if (await f.InDropbox(path) is not { Rev: { } rev }) return null;
        using var contents = f.cloud.OpenRevision(rev); using var bytes = new MemoryStream();
        await contents.CopyToAsync(bytes);
        return bytes.ToArray();
    }
}
