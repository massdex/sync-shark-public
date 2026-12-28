using SyncShark.Cases.Tests.Convergence;
using SyncShark.Cli.Shared;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.LocalFeed;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class HostChecks
{
    internal static async Task StageSweep()
    {
        await CheckPair(ResourceNames.NewId());
        await CheckPair("A");
        await InterruptedDownload();
        await NoteOfADownload();
        await NotesLeftByAStop();
        await DownloadsWithoutANote();
    }

    private static async Task NoteOfADownload()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        await DownloadNoteCase.Run((ISelectedFiles)f.Host.LocalFiles, f.Folder.CreateSubdirectory("Target").FullName, ResourceNames.DownloadNotes(f.PathToStore), default);
    }

    // Notices a deleted file that no note names or that the user put there, a note that is lost although its piece could not be deleted, one failure that
    // stops the rest, a folder in the log, and a start of the host that leaves the piece.
    private static async Task NotesLeftByAStop()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var notes = Directory.CreateDirectory(ResourceNames.DownloadNotes(f.PathToStore)).FullName;
        var target = f.Folder.CreateSubdirectory("Target").FullName;
        static string Name(char digit) => $".syncshark-{new string(digit, ResourceNames.IdLength)}.stage";
        static string Written(string folder, char digit, string text)
        {
            var path = Path.Combine(folder, Name(digit));
            File.WriteAllText(path, text);
            return path;
        }
        // The note that fails has to be read before a good one, so the notes get their contents in the order in which this folder lists them.
        const string digits = "023f";
        foreach (var digit in digits) Written(notes, digit, "");
        var listed = Directory.GetFiles(notes);
        var order = digits.OrderBy(digit => Array.IndexOf(listed, Path.Combine(notes, Name(digit)))).ToArray();
        var folderGone = Written(notes, order[0], Path.Combine(f.Folder.FullName, "Gone", Name(order[0])));
        var otherPiece = Written(target, '1', "piece"); var wrongName = Written(notes, order[1], otherPiece);
        var cutPiece = Written(target, order[2], "piece"); var torn = Written(notes, order[2], cutPiece[..^1]);
        var withoutNote = Written(target, '4', "piece");
        var piece = Written(target, order[3], "piece"); var good = Written(notes, order[3], piece);
        var user = Path.Combine(target, "Report.txt"); File.WriteAllText(user, "user");
        var finished = Path.Combine(notes, "Report.txt"); File.WriteAllText(finished, user);
        string[] stay = [folderGone, otherPiece, cutPiece, withoutNote, user, finished], go = [wrongName, torn, piece, good];
        Check.Require(stay.Concat(go).All(File.Exists), "Setup: a note, a piece or a file is missing before the start");
        var logged = new List<string>();
        SyncShark.Core.Act.DownloadNote.Clear(notes, new Loop.RepairChecks.Log(logged.Add));
        Check.Require(stay.All(File.Exists) && !go.Any(File.Exists), "Left: " + string.Join(", ", stay.Concat(go).Where(File.Exists)));
        static string Line(char digit, string outcome) => LogLine.Of("Issue", nameof(SyncShark.Core.Act.DownloadNote), Name(digit), nameof(SyncShark.Core.Act.DownloadNote.Clear), outcome);
        Check.Require(logged.SequenceEqual([Line(order[0], nameof(DirectoryNotFoundException)), .. order[1..].Select(digit => Line(digit, nameof(Outcome.Done)))]),
            "The log says: " + string.Join("; ", logged));
        var left = Written(target, '5', "piece"); var note = Written(notes, '5', left);
        Check.Require(File.Exists(left) && File.Exists(note), "Setup: the note or the piece is missing before the start");
        await f.Restart();
        Check.Require(!File.Exists(left) && !File.Exists(note) && stay.All(File.Exists), "The start of the host left the piece or its note, or deleted another file");
    }

    // The folder of the notes is a file here, so each attempt to write a note is one line in the log. Notices a download that fails for its note, and a
    // note for a file of a mounted drive or for the settings backup. Also notices a start that says nothing of a folder it cannot list, or that reports one
    // that is not there.
    private static async Task DownloadsWithoutANote()
    {
        using var pc = new PcUser();
        var blocked = pc.At("blocked"); File.WriteAllText(blocked, "file");
        var images = pc.At("images"); var run = Directory.CreateDirectory(Path.Combine(images, "run")).FullName;
        var target = Directory.CreateDirectory(pc.At("target")).FullName;
        var logged = new List<string>();
        string[] Attempts() => [.. logged.Where(line => line.Contains(nameof(SyncShark.Core.Act.DownloadNote), StringComparison.Ordinal))];
        await using var f = new HostContractChecks.Fixture(wrapLocal: _ => new SyncShark.Core.Act.LocalWrites(new Loop.RepairChecks.Log(logged.Add))
            { DownloadNotes = blocked, DriveImageRoot = images, RecoveryRoot = PcUser.Bin });
        await f.Start(); await f.AddPaused("Pair");
        async Task Download(string folder)
        {
            var saved = await ((ISelectedFiles)f.Host.LocalFiles).Export(folder, "Report.txt", file => file.WriteAsync(new byte[] { 73 }).AsTask(), default);
            Check.Require(File.ReadAllBytes(saved).Single() == 73, "The download did not arrive whole");
        }
        await Download(run);
        await f.Call(0, "settings", "save", "--path", Path.Combine(target, ResourceNames.SettingsFile));
        Check.Require(Attempts().Length == 0, "A file of a drive or the settings backup got a note: " + string.Join("; ", Attempts()));
        await Download(target);
        Check.Require(Attempts() is [var line] && line.Split(LogLine.FieldSeparator) is [_, nameof(SyncShark.Core.Act.DownloadNote), var name, nameof(SyncShark.Core.Act.DownloadNote.Write), nameof(IOException)]
            && StageNames.IsExport(name), "A note that cannot be written is not one line with only its name: " + string.Join("; ", Attempts()));
        foreach (var (folder, lines) in new (string, string[])[] { (pc.At("missing"), []),
            (blocked, [LogLine.Of("Issue", nameof(SyncShark.Core.Act.DownloadNote), "", nameof(SyncShark.Core.Act.DownloadNote.Clear), nameof(IOException))]) })
        {
            logged.Clear();
            SyncShark.Core.Act.DownloadNote.Clear(folder, new Loop.RepairChecks.Log(logged.Add));
            Check.Require(logged.SequenceEqual(lines), "The start says of " + Path.GetFileName(folder) + ": " + string.Join("; ", logged));
        }
    }

    private static async Task InterruptedDownload()
    {
        using var pc = new PcUser();
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var pair = await Loop.RepairChecks.Bound(pc.Root, f.Cloud);
        const string name = "item", remote = "/Parent/item";
        var old = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32); // The bin of the test run is shared, so these bytes are this check's own.
        var prior = f.Cloud.User.Create(remote, old);
        await f.Host.SetRunnersHeldAsync(true, default);
        await f.Host.Add(pair, default);
        try {
            var path = pc.At(name);
            var key = PathNames.Key(name);
            // Start with an ordinary synced file, not a Cloud Files placeholder backed by revision history.
            File.WriteAllBytes(path, old);
            var local = LocalStat.Read(path)!;
            var store = f.Host.Store!;
            await store.Observed.ApplyLocalAsync(pair.Id, [new(name, local)], null, default);
            var row = store.Pairs.Find(pair.Id, key)!;
            await store.Base.RecordAsync(pair.Id, [new(row, RecordKind.Synced, local, prior, null, null, 0)], default);
            Check.Require(store.Pairs.Find(pair.Id, key)?.Base?.RemoteRev == prior.Rev, "Missing pre-restart base");
            var incoming = System.Security.Cryptography.RandomNumberGenerator.GetBytes(SettingsParser.Load().StreamCopyBufferBytes + 1);
            var version = f.Cloud.User.Edit(remote, incoming, prior.Modified + 1);
            var stage = StageNames.For(pair);
            byte[] prefix = [];
            using (var output = File.Open(stage, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) {
                using var body = new GatedBody(incoming, () => {
                    using var visible = File.Open(stage, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    prefix = new byte[visible.Length];
                    visible.ReadExactly(prefix);
                    throw new EndOfStreamException();
                });
                using var hash = f.Cloud.NewHash();
                try { await ContentDigest.VerifyBody(name, version.Size, version.Hash!, body, hash, output, default); }
                catch (EndOfStreamException) { }
            }
            Check.Require(prefix.Length > 0 && prefix.Length < incoming.Length && incoming.AsSpan().StartsWith(prefix), "No visible partial download before restart");
            await f.Restart(); await HostWaits.Idle(f.Host, pair.Id);
            var basis = f.Host.Store!.Pairs.Find(pair.Id, key)?.Base;
            var bin = new RecycleBinReader().RecoveredVersions(PcUser.Bin).ToHashSet();
            Check.Require(!File.Exists(stage) && bin.Contains(VersionLedger.Id(prefix)), "Restart did not recycle the partial stage");
            Check.Require(bin.Contains(VersionLedger.Id(old)), "Restart did not recycle the old target");
            Check.Require(File.ReadAllBytes(path).SequenceEqual(incoming) && basis?.RemoteRev == version.Rev && basis?.RemoteHash == version.Hash, "Restart did not install and record the incoming version");
        } finally { await f.Host.Remove(pair.Id, "now", default); }
    }

    private static async Task CheckPair(string id)
    {
        using var pc = new PcUser();
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var pair = new PairDef(id,"Pair",pc.Root,"/",f.Cloud.Provider,"account",new([], [], Paused: true),null,null);
        await f.Host.Add(await f.Bound(pair), default);
        var own = StageNames.For(pair); var held = StageNames.For(pair);
        var other = StageNames.For(pair with { Id = pair.Id + "-other" });
        Check.Require(StageNames.IsStage(Path.GetFileName(own)), "Pair emitted a visible download stage: " + pair.Id);
        var old = Path.Combine(pair.LocalRoot, $".syncshark-{ResourceNames.NewId()}.stage");
        var ordinary = Path.Combine(pair.LocalRoot, $".syncshark-{pair.Id}-notes.stage");
        var nested = Path.Combine(Directory.CreateDirectory(Path.Combine(pair.LocalRoot, "child")).FullName, Path.GetFileName(own));
        string[] keep = [other, old, ordinary, nested];
        foreach (var path in keep) File.WriteAllText(path, "fixture");
        var first = Guid.NewGuid().ToByteArray(); var second = Guid.NewGuid().ToByteArray();
        File.WriteAllBytes(own, first);
        using (var writer = File.Open(held, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { writer.Write(second); await f.Restart(); }
        Check.Require(!File.Exists(own) && File.Exists(held) && keep.All(File.Exists), "Pair start swept the wrong files");
        var bin = new RecycleBinReader();
        Check.Require(bin.RecoveredVersions(PcUser.Bin).Contains(VersionLedger.Id(first)), "Pair start did not preserve the staged bytes in the private recovery bin");
        Check.Require(StageNames.IsStage(Path.GetFileName(other)) && StageNames.IsStage(Path.GetFileName(old)) && !StageNames.IsStage(Path.GetFileName(ordinary)), "Stage grammar changed");
        await f.Host.Remove(pair.Id, "now", default);
        Check.Require(!File.Exists(held) && keep.All(File.Exists), "Pair removal swept the wrong files");
        Check.Require(bin.RecoveredVersions(PcUser.Bin).Contains(VersionLedger.Id(second)), "Pair removal did not preserve the staged bytes in the private recovery bin");
    }

    private static async Task DriveRestored()
    {
        await using var f = new HostContractChecks.Fixture(databaseName: "fixture.db"); await f.Start();
        var pair = await f.Add("Restored"); var id = pair.Id;
        await HostWaits.Idle(f.Host, pair.Id);
        await f.Host.SetRunnersHeldAsync(true, default);
        var db = f.Host.Store!;
        var pc = await db.Observed.LocalCursorAsync(id, default);
        var cloud = await db.Observed.RemoteCursorAsync(id, default);
        await db.Pairs.SetPairErrorAsync(id, nameof(TextKey.FailRootChanged), default);
        await f.Call(0, "pairs", "root", "--pair", id, "--choice", "keep");
        Check.Require(pc != null && cloud != null && await db.Observed.LocalCursorAsync(id, default) == pc,
            "Confirming an unrelated error forgot the journal position");
        await f.Host.SetRunnersHeldAsync(false, default); await HostWaits.Idle(f.Host, pair.Id);
        var held = f.Host.CurrentLog(id)!.Path;
        await f.Call(0, "pairs", "root", "--pair", id, "--choice", "keep"); await HostWaits.Idle(f.Host, pair.Id);
        var direct = f.Host.CurrentLog(id)!.Path;
        await f.Host.SetRunnersHeldAsync(true, default);
        Check.Require(held != direct, "Keep did not restart the pair");
        foreach (var path in new[] { held, direct }) {
            var lines = await File.ReadAllLinesAsync(path);
            Check.Require(lines.Length != 0 && lines.All(line => RunEvent.TryParseStored(line, out _, out var item) && !item.RepairStage),
                "Keep started a whole or scoped Repair, or the run log was unreadable");
        }
        await db.Pairs.SetPairErrorAsync(id, nameof(TextKey.FailDriveRestored), default);
        await f.Restart();
        Check.Require(f.Host.CurrentLog(id) == null, "Restart launched a restored drive before confirmation");
        var reply = await f.Call(2, "repair", "--pair", id);
        db = f.Host.Store!;
        Check.Require(reply.Contains(Text.Get(TextKey.FailDriveRestored)) && f.Host.CurrentLog(id) == null &&
            db.Pairs.Find(id)?.LastError == nameof(TextKey.FailDriveRestored) && await db.Observed.LocalCursorAsync(id, default) == pc,
            "Repair bypassed the stop or omitted the root confirmation instruction");
        // Restart before releasing the hold: the saved change alone must require a local inventory.
        await f.Host.SetRunnersHeldAsync(true, default);
        await f.Call(0, "pairs", "root", "--pair", id, "--choice", "keep");
        Check.Require(db.Pairs.Find(id) is { LastError: null } && await db.Observed.LocalCursorAsync(id, default) == null &&
            await db.Observed.RemoteCursorAsync(id, default) == cloud, "Confirm did not clear just the error and local position");
        await f.Restart(); await HostWaits.Idle(f.Host, pair.Id);
        Check.Require(f.Host.Progress(id)?.LastRepairEnd != null && await f.Host.Store!.Observed.LocalCursorAsync(id, default) != null,
            "Confirmed pair did not inventory the drive on restart");
    }

    public static async Task Run()
    {
        await DriveRestored();
        await Rename();
        if (PlaceholdersChecks.RegistrationAvailable(Path.GetTempPath(), nameof(HostChecks))) {
            await PausedRegistration();
            await RemovalAndList();
            await Topology();
            await KeepDuringTurn();
            await OpenDuringActivityDenial();
        }
        await PauseScope();
        await FolderGoneAtStart();
        await Check.All(
            new(nameof(LinkToAnotherDrive), LinkToAnotherDrive),
            new(nameof(LinkThatRefuses), LinkThatRefuses),
            new(nameof(ReaderOutlivesItsFirstPair), ReaderOutlivesItsFirstPair),
            new(nameof(WaysThroughLinks), () => { WaysThroughLinks(); return Task.CompletedTask; }));
        Probe? probe = null;
        await using var f = new HostContractChecks.Fixture(cloud => probe = new Probe(cloud)); await f.Start();
        var a = await f.Add("A"); var b = await f.Add("B"); await f.Call(0,"pause","--pair",b.Id);
        await f.Call(2,"repair","--pair",b.Id);
        Check.Require(f.Providers == 1, "Pairs on one account constructed separate providers");
        await ResumeOnePair(f, a, b);
        await RetryOneItem(f, a, probe!);
        await InterruptedRepairs(f, a, probe!);
    }

    // The program starts while the folder on the PC is gone: the notice that the Dropbox folder was replaced stays.
    private static async Task FolderGoneAtStart()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var pair = await f.AddPaused("Pair A"); var away = pair.LocalRoot + ".away";
        await f.Host.Store!.Pairs.SetPairErrorAsync(pair.Id, nameof(TextKey.FailRootChanged), default);
        await f.Host.Store.Pairs.SetPausedAsync([pair.Id], false, default);
        Directory.Move(pair.LocalRoot, away);
        try {
            await f.Restart();
            await HostWaits.Until("the pair waited to read its folder again", () => f.Host.Loop(pair.Id)?.Activity?.Kind == PairActivityKind.WaitForRetry);
            var shown = f.Host.Store!.Pairs.Find(pair.Id)!.LastError;
            Check.Require(shown == nameof(TextKey.FailRootChanged), $"The start replaced the notice about the Dropbox folder with {shown ?? "no notice"}");
        } finally { Directory.Move(away, pair.LocalRoot); }
    }

    // The way to a pair's folder goes through a link to another drive: its changes arrive, and no other pair waits because of it.
    private static async Task LinkToAnotherDrive()
    {
        var other = Path.GetPathRoot(Environment.CurrentDirectory)!;
        if (PathNames.Same(other, Path.GetPathRoot(Path.GetTempPath())!) || new DriveInfo(other).DriveFormat != "NTFS" || !JournalDevice.TryQueryJournalState(other, out _, out _)) {
            Check.Missing += $" {nameof(LinkToAnotherDrive)}: the working folder is not on a second NTFS drive with a change journal.";
            return;
        }
        static async Task Linked(Func<HostContractChecks.Fixture, PairDef, Task> act)
        {
            var real = Directory.CreateDirectory(Path.GetRandomFileName());
            try {
                await using var f = new HostContractChecks.Fixture(); await f.Start();
                Directory.CreateSymbolicLink(Path.Combine(f.Folder.FullName, "alias"), real.FullName);
                var pair = await f.AddPaused("alias/Linked"); Write(pair, "old");
                await f.Host.Pause(pair, false, default); await InDropbox(f, pair, "old"); await HostWaits.Idle(f.Host, pair.Id);
                await act(f, pair);
            } finally { real.Delete(true); }
        }
        await Check.All(
            new("A new file", () => Linked(async (f, pair) => { Write(pair, "new"); await InDropbox(f, pair, "new"); })),
            new("A deletion", () => Linked(async (f, pair) => { File.Delete(Path.Combine(pair.LocalRoot, "old")); await InDropbox(f, pair, "old", there: false); })),
            new("An ordinary pair beside a hard link", () => Linked(async (f, _) => {
                var pair = await f.AddPaused("Ordinary"); await f.Host.Pause(pair, false, default); await HostWaits.Idle(f.Host, pair.Id);
                var file = Path.Combine(f.Folder.FullName, "file"); File.WriteAllText(file, "fixture");
                IdentityPathsChecks.Link(file + ".alias", file); Write(pair, "made"); await InDropbox(f, pair, "made");
                File.Delete(file + ".alias"); Write(pair, "removed"); await InDropbox(f, pair, "removed");
            })),
            new("A new file after a refusal", () => Linked(async (f, pair) => {
                await f.Stop();
                await Refused(new DirectoryInfo(Path.Combine(f.Folder.FullName, "alias")).LinkTarget!, async () => { await f.Restart(); await WaitsWith(f, pair, TextKey.RootLocalAccessDenied); });
                Write(pair, "new"); await InDropbox(f, pair, "new");
            })),
            new("A new file after links to each other", () => Linked(async (f, pair) => {
                await f.Stop();
                var alias = Path.Combine(f.Folder.FullName, "alias");
                await Circular(alias, new DirectoryInfo(alias).LinkTarget!, async () => { await f.Restart(); await WaitsWith(f, pair, TextKey.RootLocalIdentityUnavailable); });
                // A scan after the recovery can find the first file; only the change reader finds the second one.
                foreach (var name in new[] { "first", "new" }) { Write(pair, name); await InDropbox(f, pair, name); await HostWaits.Idle(f.Host, pair.Id); }
                Check.Require(f.Host.Progress(pair.Id)!.LastRepairEnd == null, "The way that was right again started a scan");
            })),
            new("A pair on that drive while the folder refuses", () => Linked((f, pair) => RefusesWhileRunning(f, pair, "alias/Ordinary"))));
    }

    // The folder of a running pair refuses to be read: only that pair waits, with its notice, and it goes on by itself without a scan.
    private static async Task RefusesWhileRunning(HostContractChecks.Fixture f, PairDef refused, string name)
    {
        var ordinary = await f.AddPaused(name); await f.Host.Pause(null, false, default);
        await HostWaits.Idle(f.Host, refused.Id); await HostWaits.Idle(f.Host, ordinary.Id);
        var scanned = f.Host.Progress(refused.Id)!.LastRepairEnd;
        var rights = AclFixture.Deny(refused.LocalRoot, AclFixture.MetadataAccess);
        try {
            Write(ordinary, "file"); IdentityPathsChecks.Link(Path.Combine(ordinary.LocalRoot, "second"), Path.Combine(ordinary.LocalRoot, "file")); Write(ordinary, "during");
            foreach (var made in new[] { "file", "second", "during" }) await InDropbox(f, ordinary, made);
            await WaitsWith(f, refused, TextKey.RootLocalAccessDenied);
        } finally { AclFixture.Restore(refused.LocalRoot, rights); }
        Write(refused, "after"); await InDropbox(f, refused, "after"); await HostWaits.Idle(f.Host, refused.Id);
        Check.Require(f.Host.Store!.Pairs.Find(refused.Id) is { LastError: null } && f.Host.Progress(refused.Id)!.LastRepairEnd == scanned,
            "The folder that opened again kept its notice or was scanned");
    }

    private static void Write(PairDef pair, string name) => File.WriteAllText(Path.Combine(pair.LocalRoot, name), name);
    private static Task InDropbox(HostContractChecks.Fixture f, PairDef pair, string name, bool there = true) => HostWaits.Until(
            $"{pair.RemoteRoot}/{name} {(there ? "arrived in" : "went from")} Dropbox", () => f.Cloud.Snapshot(pair.RemoteRoot).Entries.Any(e => e.Path == pair.RemoteRoot + "/" + name) == there);
    private static Task WaitsWith(HostContractChecks.Fixture f, PairDef pair, TextKey notice) => HostWaits.Until($"{pair.Name} stayed On and waited with {notice}", () =>
        f.Host.Store!.Pairs.Find(pair.Id) is { Rules.Paused: false } saved && saved.LastError == notice.ToString() && f.Host.Loop(pair.Id)?.Activity?.Kind == PairActivityKind.WaitForRetry);

    // Takes the rights to a folder and to the pair folder in it away: Windows opens a folder below one that refuses.
    private static async Task Refused(string real, Func<Task> act)
    {
        var inner = Path.Combine(real, "Linked"); var innerRights = AclFixture.Deny(inner, AclFixture.MetadataAccess);
        try {
            var rights = AclFixture.Deny(real, AclFixture.MetadataAccess);
            try { await act(); }
            finally { AclFixture.Restore(real, rights); }
        } finally { AclFixture.Restore(inner, innerRights); }
    }

    private static async Task Circular(string alias, string real, Func<Task> act)
    {
        var other = alias + ".other"; Directory.Delete(alias);
        Directory.CreateSymbolicLink(alias, other); Directory.CreateSymbolicLink(other, alias);
        try { await act(); }
        finally { Directory.Delete(alias); Directory.Delete(other); Directory.CreateSymbolicLink(alias, real); }
    }

    // The program starts while the link on the way to a pair's folder leads to no folder that opens: that pair keeps its notice and goes on by itself, and no other pair waits.
    private static async Task LinkThatRefuses()
    {
        static async Task Started(bool circular, Func<HostContractChecks.Fixture, PairDef, PairDef, Task> during, Func<HostContractChecks.Fixture, PairDef, Task>? after = null)
        {
            await using var f = new HostContractChecks.Fixture(); await f.Start();
            var real = f.Folder.CreateSubdirectory("real").FullName; var alias = Path.Combine(f.Folder.FullName, "alias");
            Directory.CreateSymbolicLink(alias, real);
            var linked = await f.AddPaused("alias/Linked"); var ordinary = await f.AddPaused("Ordinary");
            await f.Host.Pause(null, false, default); await HostWaits.Idle(f.Host, linked.Id); await HostWaits.Idle(f.Host, ordinary.Id);
            await f.Stop();
            async Task Act() { await f.Restart(); await during(f, linked, ordinary); }
            await (circular ? Circular(alias, real, Act) : Refused(real, Act));
            if (after != null) await after(f, linked);
        }
        static async Task GoesOn(HostContractChecks.Fixture f, PairDef pair) { Write(pair, "after"); await InDropbox(f, pair, "after"); }
        static async Task Syncs(HostContractChecks.Fixture f, PairDef pair) { Write(pair, "during"); await InDropbox(f, pair, "during"); }
        await Check.All(
            new("A running pair, refused", async () => {
                await using var f = new HostContractChecks.Fixture(); await f.Start();
                await RefusesWhileRunning(f, await f.AddPaused("Linked"), "Ordinary");
            }),
            new("The pair itself, refused", () => Started(circular: false, (f, linked, _) => WaitsWith(f, linked, TextKey.RootLocalAccessDenied), GoesOn)),
            new("The pair itself, links to each other", () => Started(circular: true, (f, linked, _) => WaitsWith(f, linked, TextKey.RootLocalIdentityUnavailable), GoesOn)),
            new("An ordinary pair, refused", () => Started(circular: false, (f, _, ordinary) => Syncs(f, ordinary))),
            new("An ordinary pair, links to each other", () => Started(circular: true, (f, _, ordinary) => Syncs(f, ordinary))));
    }

    private static string AbsentDrive() => Enumerable.Range('A', 26).Select(letter => (char)letter + @":\").Except(DriveInfo.GetDrives().Select(drive => drive.Name)).Last();

    private sealed class FailingJournal : IVolumeJournal
    {
        private readonly IVolumeJournal real = new UsnJournal();
        private int failures;
        internal volatile string? Failure;
        internal readonly TaskCompletionSource FailedAgain = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public (ulong, JournalPosition) Retained(string root) => real.Retained(root);
        public async Task<NtfsUsnPage> ReadAsync(string root, JournalPosition from, JournalPosition? end, int bytes, CancellationToken ct)
        {
            var page = await real.ReadAsync(root, from, end, bytes, ct);
            if (Failure is not {} failure) return page;
            if (++failures > 1) FailedAgain.TrySetResult(); // The line of the first failure stands by now.
            throw new IOException(failure);
        }
    }

    // The session of one pair starts the reader of a drive; when that pair has stopped, a failure of the reader stands in the app's log and not in the pair's.
    private static async Task ReaderOutlivesItsFirstPair()
    {
        const string failure = "fixture reader failure";
        var journal = new FailingJournal(); List<string> readers = []; string apps, own;
        await using var f = new HostContractChecks.Fixture(observe: (root, store) => { readers.Add(root); return new VolumeFeed(root, store, new SyncShark.Host.Host.DiagnosticLog(), journal); });
        var appFolder = f.Folder.CreateSubdirectory("app").FullName;
        using (LogFiles.OpenApp(appFolder)) {
            await f.Start();
            var real = f.Folder.CreateSubdirectory("real").FullName; var alias = Path.Combine(f.Folder.FullName, "alias");
            Directory.CreateSymbolicLink(alias, real);
            var first = await f.AddPaused("alias/Linked"); await f.Host.Pause(first, false, default); await HostWaits.Idle(f.Host, first.Id);
            await f.Stop(); readers.Clear();
            Directory.Delete(alias); Directory.CreateSymbolicLink(alias, AbsentDrive() + "gone");
            await f.Restart(); await WaitsWith(f, first, TextKey.LocalRootMissing);
            Check.Require(!readers.Contains(Path.GetPathRoot(real)!), "The reader of the drive was started before the session of the pair");
            Directory.Delete(alias); Directory.CreateSymbolicLink(alias, real); await HostWaits.Idle(f.Host, first.Id);
            var second = await f.AddPaused("Ordinary"); await f.Host.Pause(second, false, default); await HostWaits.Idle(f.Host, second.Id);
            await f.Host.Pause(first, true, default);
            journal.Failure = failure; Write(second, "wakes the reader");
            await HostWaits.Comes("the reader failed twice", journal.FailedAgain.Task);
            await f.Stop();
            own = string.Concat(Directory.GetFiles(f.LogFolder, first.Id + "*").Select(File.ReadAllText));
        }
        apps = string.Concat(Directory.GetFiles(appFolder, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
        Check.Require(apps.Contains(failure) && own.Length != 0 && !own.Contains(failure), $"The failure of the reader stands in the app's log: {apps.Contains(failure)}, in the log of the stopped pair: {own.Contains(failure)}");
    }

    // Notices a way that depends on the target being there or being allowed to open, and a link in the middle that is left in the answer.
    private static void WaysThroughLinks()
    {
        using var pc = new PcUser();
        var root = SyncRoot.Physical(pc.Root); var real = Directory.CreateDirectory(pc.At("real")).FullName; Directory.CreateDirectory(Path.Combine(real, "in"));
        var absent = AbsentDrive();
        void Link(string name, string target) => Directory.CreateSymbolicLink(pc.At(name), target);
        Link("link", real); Link("relative", "real"); Link("second", Path.Combine(pc.Root, "link")); Link("middle", Path.Combine(pc.Root, "link", "in")); pc.Junction("", "junction", "real");
        Link("gone", Path.Combine(pc.Root, "link", "gone")); Link("unplugged", absent + "folder"); Link("one", Path.Combine(pc.Root, "other")); Link("other", Path.Combine(pc.Root, "one"));
        List<string> wrong = [];
        void Leads(string name, params string[] expected)
        {
            string found;
            try { found = SyncRoot.Physical(Path.Combine(pc.Root, name)); }
            catch (Exception e) { found = e.GetType().Name; }
            if (!expected.Any(path => PathNames.Same(found, path))) wrong.Add($"{name} led to {found}");
        }
        var folder = Path.Combine(root, "real"); var inside = Path.Combine(folder, "in");
        void All()
        {
            foreach (var name in new[] { "real", "link", "relative", "second", "junction" }) { Leads(name, folder); Leads(name + "/in", inside); }
            Leads("middle", inside); Leads("gone", Path.Combine(folder, "gone")); Leads("unplugged/in", absent + @"folder\in");
            Leads("one", Path.Combine(root, "one"), Path.Combine(root, "other"));
        }
        All();
        var innerRights = AclFixture.Deny(Path.Combine(real, "in"), AclFixture.MetadataAccess);
        try {
            var rights = AclFixture.Deny(real, AclFixture.MetadataAccess);
            try { All(); }
            finally { AclFixture.Restore(real, rights); }
        } finally { AclFixture.Restore(Path.Combine(real, "in"), innerRights); }
        Check.Require(wrong.Count == 0, string.Join("; ", wrong));
    }

    private static async Task ResumeOnePair(HostContractChecks.Fixture f, PairDef a, PairDef b)
    {
        var logs = Path.Combine(f.Folder.FullName, ResourceNames.LogsFolder);
        string[] Runs(string id) => Directory.GetFiles(logs, id + ResourceNames.LogNameSeparator + ResourceNames.LogPattern);
        var runA = Runs(a.Id).Single(); await f.Call(0,"resume","--pair",b.Id);
        await f.Call(0,"pause","--pair",b.Id); await f.Call(0,"resume","--pair",b.Id);
        Check.Require(Runs(a.Id).SequenceEqual([runA]) && Runs(b.Id).Length == 3, "Pair resume restarted an unrelated loop");
        await HostWaits.Idle(f.Host,a.Id); await HostWaits.Idle(f.Host,b.Id);
    }

    private static async Task RetryOneItem(HostContractChecks.Fixture f, PairDef a, Probe probe)
    {
        // A Retry decides its one item again; an unread file of the PC keeps its notice and is not scanned.
        // Seed only the store: neither filesystem nor remote feed can wake this idle pair, so only the Retry runs the turn.
        var store = f.Host.Store!;
        const string unread = "unread";
        // Synced once, so that it keeps its notice without a file on the disk.
        await store.Observed.ApplyLocalAsync(a.Id, [new(unread, new(false, 1, 1, 1))], null, default);
        var synced = store.Pairs.Find(a.Id, PathNames.Key(unread))!;
        await store.Base.RecordAsync(a.Id, [new(synced, RecordKind.Synced, synced.Local, null, null, null, 0)], default);
        await using (var session = await store.Observed.OpenRepairAsync(a.Id, false, PathNames.Key(unread), default)) {
            await session.AddLocalAsync([new(unread, LocalFacts.Unread(false))], default); await session.MergeAsync(true, false, default);
        }
        var read = probe.Hold(nameof(IRemoteReader.ReadOneAsync)); var lists = probe.Lists;
        await f.Call(0, "retry", "--pair", a.Id, "--rel", unread);
        try { await HostWaits.Until("the retried item was decided or read", () => store.Pairs.Find(a.Id, PathNames.Key(unread))?.Tries is > 0 || read.Entered.Task.IsCompleted); }
        finally { read.Release.TrySetResult(); }
        Check.Require(!read.Entered.Task.IsCompleted && probe.Lists == lists && store.Pairs.VisibleNotice(a.Id, unread) != null,
            "A Retry started a Repair instead of deciding its one item: read " + (read.Entered.Task.IsCompleted ? read.Entered.Task.Result : "none") + ", lists " + lists + " -> " + probe.Lists);
        await HostWaits.Idle(f.Host,a.Id);
    }

    private static async Task InterruptedRepairs(HostContractChecks.Fixture f, PairDef a, Probe probe)
    {
        var api = new HostApi(f.Host,f.Commands); var args = new[] {"repair", "--pair", a.Id};
        var depart = probe.Hold(nameof(IRemoteReader.ListAsync)); using (var client = new CancellationTokenSource()) {
            var waiting = FixtureCommand.Run(args, api, TextWriter.Null, TextWriter.Null, client.Token); await HostWaits.Comes("the Repair listed Dropbox", depart.Entered.Task, waiting);
            client.Cancel(); try { await HostWaits.Comes("the departed client's command ended", waiting); throw new InvalidDataException("Client departure retained the waiter"); }
            catch (OperationCanceledException) when (client.IsCancellationRequested) { }
            Check.Require(f.Host.Progress(a.Id)?.Phase == PairPhase.Repairing, "Client departure stopped the pair"); depart.Release.TrySetResult();
        }
        await HostWaits.Idle(f.Host,a.Id);
        await f.Call(0, "pairs", "exclude", "--pair", a.Id, "--rel", "Later");
        await f.Call(0, "pairs", "include", "--pair", a.Id, "--rel", "Later");
        await HostWaits.Idle(f.Host,a.Id);
        var interrupt = probe.Hold(nameof(IRemoteReader.ListAsync));
        var paused = f.Call(1,args); await HostWaits.Comes("the second Repair listed Dropbox", interrupt.Entered.Task, paused); await f.Call(0,"pause","--pair",a.Id); await HostWaits.Comes("the interrupted Repair ended", paused);
        var beforeResume = probe.Lists; await f.Call(0,"resume","--pair",a.Id); await HostWaits.Idle(f.Host,a.Id);
        Check.Require(probe.Lists > beforeResume, "Resume did not replay the interrupted Repair");
        f.Cloud.Faults.Add(new(nameof(f.Cloud.ListAsync),0,1,FaultKind.ListingFailed));
        var partial = await f.Call(1,args); Check.Require(partial.Contains("remote=0"), "A failed side returned before its terminal summary");
    }

    private static async Task PauseScope()
    {
        await using var f = new HostContractChecks.Fixture(registerShellRoots: true); await f.Start();
        var a = await f.Add("A"); var b = await f.Add("B");
        await f.Call(0, "pause", "--pair", b.Id); await f.Call(0, "pause");
        try { await f.Host.Pause(null, false, new CancellationToken(canceled: true)); throw new InvalidDataException("Cancelled list succeeded"); }
        catch (OperationCanceledException) { }
        void CheckPaused() => Check.Require(f.Host.Progress(a.Id) != null && f.Host.Progress(b.Id) == null, "Only the individually paused pair should stay paused");
        Check.Require((await f.Host.List(default)).All(p => p.Rules.Paused), "Cancelled resume cleared saved pauses");
        await f.Call(0, "resume", "--pair", a.Id); CheckPaused();
        var path = Path.Combine(b.LocalRoot, "body");
        CloudFiles.Register(b);
        var oldIcon = Path.Combine(f.Folder.FullName, "active", "Sync Shark.exe") + ",0";
        using (var key = OpenRegistration(b, writable: true)) key.SetValue("IconResource", oldIcon);
        CheckLabel(b, oldIcon);
        var rev = f.Cloud.User.Create("/B/body", [1]);
        CloudFiles.CfCreatePlaceholders(b.LocalRoot, "body", (rev.Rev!, rev.Hash!, rev.Size), DateTimeOffset.UtcNow);
        f.Cloud.User.Edit("/B/body", [2]);
        await f.Restart(); CheckPaused();
        CheckLabel(b, Environment.ProcessPath + ",0");
        Check.Require(LocalFacts.IsOnlineOnlyAttributes(LocalStat.Read(path)!.Cloud) && File.ReadAllBytes(path).SequenceEqual(new byte[]{1}) &&
            f.Host.Progress(b.Id) == null, "Paused open after restart must fetch the recorded revision without starting sync");
        await f.Call(0, "resume"); await f.Restart();
        Check.Require(f.Host.Progress(a.Id) != null && f.Host.Progress(b.Id) != null, "Both pairs should run after Resume all and restart");
        var first = (await f.Host.List(default))[0];
        using var fault = f.Host.CurrentLog(first.Id)!.Watch((_,_) => throw new IOException("Fixture log fault"), out _);
        await f.Host.Rules(first, r => r with { Ignores = [new(IgnoreRule.KindName.FileName, "fault")] }, default);
        await HostWaits.Until(f.Host, "the pair with a faulted log stopped", () => f.Host.Progress(first.Id) == null);
        await f.Call(1, "pause");
        Check.Require((await f.Host.List(default)).All(p => p.Rules.Paused) && f.Host.Progress(first.Id == a.Id ? b.Id : a.Id) == null, "Faulted first pair prevented a complete drain or retry");
        await f.Call(0, "resume");
        Check.Require(f.Host.Progress(a.Id) != null && f.Host.Progress(b.Id) != null, "Resume all did not recover both paused pairs");
    }
    private static Microsoft.Win32.RegistryKey OpenRegistration(PairDef pair, bool writable = false) =>
        Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager\" + CloudFiles.ShellId(pair.Id), writable)
        ?? throw new InvalidDataException("Fixture registration missing");
    private static void CheckLabel(PairDef pair, string? icon = null) {
        using var key = OpenRegistration(pair);
        Check.Require(Equals(key.GetValue("DisplayNameResource"), pair.Name), "Registered pair label was not refreshed");
        if (icon != null) Check.Require(Equals(key.GetValue("IconResource"), icon), "Registered executable icon path did not match");
    }
    private static async Task Rename()
    {
        Probe? probe = null;
        await using var f = new HostContractChecks.Fixture(cloud => probe = new Probe(cloud), registerShellRoots: true); await f.Start();
        var pair = await f.Add("Original"); await HostWaits.Idle(f.Host,pair.Id);
        var listings = probe!.Lists; var progress = f.Host.Progress(pair.Id);
        var registered = PlaceholdersChecks.RegistrationAvailable(pair.LocalRoot,nameof(Rename));
        if (registered) CheckLabel(pair);
        await f.Call(2,"pairs","rename","--pair",pair.Id,"--name","  ");
        Check.Require(f.Host.Store!.Pairs.Find(pair.Id)!.Name == pair.Name,"Blank rename changed the name");
        await f.Call(0,"pairs","rename","--pair",pair.Id,"--name","New name");
        var saved = f.Host.Store.Pairs.Find(pair.Id)!;
        Check.Require(saved.Name == "New name" && saved.FirstSyncDone && saved.Roots == pair.Roots,"Rename replaced or reset the pair");
        if (registered) CheckLabel(saved);
        Check.Require(f.Host.Progress(pair.Id) == progress && probe.Lists == listings,"Rename restarted the pair or ran Repair");
    }
    private static async Task PausedRegistration()
    {
        await using var f = new HostContractChecks.Fixture(registerShellRoots: true);
        var plain = LocalWalkChecks.Pair(f.Folder.CreateSubdirectory("paused").FullName);
        var pair = plain with { Id = ResourceNames.NewId(), Rules = plain.Rules with { Paused = true } };
        await using (var store = await SyncShark.Core.Store.Db.OpenAsync(f.PathToStore,default)) await store.Pairs.AddAsync(pair,default);
        CloudFiles.Register(pair with { Name = "Old label" });
        await f.Start(); CheckLabel(pair);
        Check.Require(f.Host.Progress(pair.Id) == null, "Refreshing the shell started a paused pair");
    }
    private static async Task RemovalAndList()
    {
        await using var f = new HostContractChecks.Fixture(registerShellRoots: true); await f.Start();
        var pair = await f.AddPaused("A"); var host = f.Host;
        var missing = await f.AddPaused("Missing");
        CloudFiles.Register(pair with { Name = "Old label" });
        try {
            await f.Call(0, "pairs", "explorer-icon", "--pair", pair.Id, "--choice", "dropbox");
            CheckLabel(pair);
            Directory.Delete(missing.LocalRoot);
            try {
                var output = await f.Call(0,"online-only","list");
                Check.Require(output.StartsWith(pair.Name + "  ", StringComparison.Ordinal), "Unavailable pair hid the registered pair");
                await host.Remove(missing.Id, null, default);
                Check.Require((await host.List(default)).Single().Id == pair.Id, "Unavailable pair was not removed");
            } finally { Directory.CreateDirectory(missing.LocalRoot); }
            var folder = Directory.CreateDirectory(Path.Combine(pair.LocalRoot, "exclu\u0301ded"));
            f.Cloud.User.CreateFolder("/A/exclúded");
            void Pointer(string name, byte[] body) {
                var r = f.Cloud.User.Create("/A/exclúded/" + name, body);
                CloudFiles.CfCreatePlaceholders(folder.FullName, name, (r.Rev!, r.Hash!, r.Size), DateTimeOffset.UtcNow);
            }
            Pointer("file", [1, 2]); Pointer("empty", []);
            var path = Path.Combine(folder.FullName, "file");
            await host.Store!.Observed.ApplyLocalAsync(pair.Id, [new("exclúded/file", LocalStat.Read(path))], null, default);
            await host.Rules(pair, r => r with { Exclusions = [new("exclu\u0301ded")] }, default);
            pair = (await host.List(default)).Single();
            var listing = await f.Call(0,"online-only","list","--pair",pair.Id);
            var lines = listing.Split(Environment.NewLine);
            Check.Require(lines.Where(l => l.Length != 0).Skip(1).Single() == "exclúded/file  " + Text.Get(TextKey.OnlineOnlyPointer) + "  " + Text.Get(TextKey.OnlineOnlyExcluded), "List must show only the stored candidate");
            Check.Require(lines[0].Contains(Text.Get(TextKey.OnlineOnlyPaused)) && LocalFacts.IsOnlineOnlyAttributes(LocalStat.Read(path)!.Cloud), "List recalled data or omitted pause state");
            Check.Require((await host.Remove(pair.Id, null, default)).Effect == "needsChoice", "Remove did not present the choices");
            await host.Remove(pair.Id, "cancel", default);
            Check.Require(SyncRoot.Binding(pair) == true && (await host.List(default)).Count == 1, "Cancel changed the pair");
            var blocked = Path.Combine(pair.LocalRoot, "blocked"); File.WriteAllText(blocked, "fixture");
            var acl = TestDoubles.AclFixture.Deny(blocked, TestDoubles.AclFixture.MetadataAccess);
            try {
                var said = await f.Call(CliSyntax.TransientExitCode, "pairs", "remove", "--pair", pair.Id, "--choice", "download");
                Check.Require(said.Contains("blocked") && SyncRoot.Binding(pair) == true && (await host.List(default)).Count == 1, "Failure lost registration, rows or failing path: " + said);
            } finally { TestDoubles.AclFixture.Restore(blocked, acl); }
            Check.Require(File.ReadAllBytes(path).SequenceEqual(new byte[] {1, 2}), "Paused open returned wrong bytes");
            listing = await f.Call(0,"online-only","list","--pair",pair.Id);
            Check.Require(!listing.Split(Environment.NewLine).Single(l => l.StartsWith("exclúded/file  ")).Contains(Text.Get(TextKey.OnlineOnlyPointer)), "Paused open still shown cold");
            Check.Require((await f.Call(0, "pairs", "remove", "--pair", pair.Id, "--choice", "download")).TrimEnd() == "Pair A was removed. Your files were not deleted.", "A removal after a choice has other words");
            Check.Require(SyncRoot.Binding(pair) == null && File.ReadAllBytes(path).SequenceEqual(new byte[] {1, 2}) && File.Exists(Path.Combine(folder.FullName, "empty")), "Download lost an excluded or empty file");
            pair = await f.AddPaused("B"); CloudFiles.Register(pair);
            var cold = f.Cloud.User.Create("/B/cold", [3]);
            CloudFiles.CfCreatePlaceholders(pair.LocalRoot, "cold", (cold.Rev!,cold.Hash!,cold.Size), DateTimeOffset.UtcNow);
            f.Cloud.Faults.Add(new(nameof(IRemoteReader.DownloadAsync), 0, 1, FaultKind.AccessDenied));
            await host.Remove(pair.Id, "now", default);
            Check.Require(f.Cloud.Faults.PendingCount == 1 && SyncRoot.Binding(pair) == null && !File.Exists(Path.Combine(pair.LocalRoot, "cold")) &&
                (await f.Cloud.ReadOneAsync("/B/cold", default)).Facts == cold && (await host.List(default)).Count == 0, "Now downloaded or changed remote data");
        } finally { await CleanRoots(f); }
    }

    private static async Task CleanRoots(HostContractChecks.Fixture f)
    {
        var pairs = await f.Host.List(default); await f.Stop();
        foreach (var p in pairs)
            if (PathNames.RelativeUnderLocalRoot(SyncRoot.Physical(f.Folder.FullName), SyncRoot.Physical(p.LocalRoot)) != null && SyncRoot.Binding(p) == true)
                CloudFiles.Unregister(p.Id);
    }

    // The program starts with two pairs of which the first cannot start: that one is Off with its problem, the other one syncs.
    internal static async Task OtherPairsStart()
    {
        var refuse = false;
        ILocalObserver Observe(string root, IObservedStore store)
        {
            if (!refuse) return HostContractChecks.Fixture.Observe(root, store);
            refuse = false; throw new IOException("Observer unavailable");
        }
        await using var f = new HostContractChecks.Fixture(observe: Observe); await f.Start();
        foreach (var name in new[] { "First", "Second" })
            File.WriteAllText(Path.Combine((await f.AddPaused(name)).LocalRoot, "item"), name);
        await f.Host.Store!.Pairs.SetPausedAsync((await f.Host.List(default)).Select(p => p.Id), false, default);
        refuse = true;
        await f.Restart();
        var pairs = await f.Host.List(default); var (off, on) = (pairs[0], pairs[1]);
        Check.Require(!refuse && off is { LastError: nameof(TextKey.PairNotSyncing), Rules.Paused: true } && f.Host.Progress(off.Id) == null,
            $"The pair that cannot start: paused {off.Rules.Paused}, {off.LastError}");
        bool Sent(PairDef pair) => f.Cloud.Snapshot(pair.RemoteRoot).Entries.Any(e => e.Path == pair.RemoteRoot + "/item");
        await HostWaits.Until("the other pair sent its file", () => Sent(on));
        Check.Require(!Sent(off) && on is { LastError: null, Rules.Paused: false }, "The other pair took the problem, or the pair that is Off sent its file");
    }

    // The network hold ends, all pairs are switched On, or one is changed: each time the pair that cannot start is Off with its problem, and the other one runs.
    internal static async Task OtherPairsGoOn()
    {
        foreach (var start in new[] { "release", "resume", "change" })
        {
            var stages = new Dictionary<string, Exception>();
            await using var f = new HostContractChecks.Fixture(wrapLocal: files => new CommandsChecks.LaunchFailures(files, stages)); await f.Start();
            var first = await f.AddPaused("First"); var second = await f.AddPaused("Second");
            PairDef Saved(PairDef pair) => f.Host.Store!.Pairs.Find(pair.Id)!;
            if (start != "resume") await f.Host.Pause(null, false, default);
            if (start == "release") await f.Host.SetRunnersHeldAsync(true, default);
            CommandsChecks.Stage(stages, first, new InvalidOperationException("fixture detail"));
            if (start == "release") await f.Host.SetRunnersHeldAsync(false, default);
            else if (start == "resume") await f.Host.Pause(null, false, default);
            else await f.Host.Root(Saved(first), null, await f.Host.ReadRoots(first, default), default);
            Check.Require(f.Host.Progress(first.Id) == null && Saved(first) is { LastError: nameof(TextKey.PairNotSyncing), Rules.Paused: true },
                $"The pair that cannot start after a {start}: paused {Saved(first).Rules.Paused}, {Saved(first).LastError}");
            Check.Require(f.Host.Progress(second.Id) != null && Saved(second) is { LastError: null, Rules.Paused: false }, $"The other pair did not run after a {start}");
        }
    }

    private static async Task Topology()
    {
        await using var f = new HostContractChecks.Fixture(registerShellRoots: true); await f.Start(); var host = f.Host;
        var group = f.Folder.CreateSubdirectory("group");
        async Task<PairDef> Add(string name, string path) {
            f.Cloud.User.CreateFolder("/" + name);
            var p = new PairDef(ResourceNames.NewId(), name, path, "/" + name, f.Cloud.Provider, "account", new([], [], FirstSyncs: [new("", FirstRunPolicy.LocalWins, OneSidePolicy.RespectDeletes)]), null, null);
            await host.Add(await f.Bound(p), default); return (await host.List(default)).Single(x => x.Id == p.Id);
        }
        try {
            var a = await Add("first", group.CreateSubdirectory("a").FullName);
            var b = await Add("second", group.CreateSubdirectory("b").FullName);
            await HostWaits.Idle(host,a.Id); await HostWaits.Idle(host,b.Id);
            using (var pc = new Convergence.PcUser()) {
                Directory.CreateDirectory(pc.At("real/child")); pc.Junction("", "alias", "real");
                var paths = SyncRoot.Paths([a with { LocalRoot = pc.At("real") }, b with { LocalRoot = Path.Combine(pc.Root, "alias", "child") }]);
                Check.Require(!SyncRoot.Eligible(a.Id, paths) && !SyncRoot.Eligible(b.Id, paths),
                    "Physical alias escaped overlap detection");
            }
            var held = Path.Combine(b.LocalRoot, "held"); File.WriteAllText(held, "fixture");
            var acl = TestDoubles.AclFixture.Deny(held, TestDoubles.AclFixture.MetadataAccess);
            try {
                try { await Add("overlap", group.FullName); throw new InvalidOperationException("Enclosing add committed after incomplete walk"); }
                catch (ItemFailedException e) { Check.Require(e.Message.Contains("held") && SyncRoot.Binding(a) == true && SyncRoot.Binding(b) == true &&
                    host.Progress(a.Id) != null && host.Progress(b.Id) != null && (await host.List(default)).Count == 2, "Failed demotion changed config or did not relaunch both members"); }
            } finally { TestDoubles.AclFixture.Restore(held, acl); }
            var parent = await Add("outer", group.FullName);
            Check.Require(SyncRoot.Binding(a) == null && SyncRoot.Binding(b) == null, "Overlapping members remained registered");
            await host.Remove(parent.Id, "now", default); await HostWaits.Idle(host,a.Id); await HostWaits.Idle(host,b.Id);
            Check.Require(SyncRoot.Binding(a) == true && SyncRoot.Binding(b) == true, "Idle survivors were not promoted");
            await f.Call(0, "pause", "--pair", a.Id);
            var r = f.Cloud.User.Create("/first/reset", [4]); var file = Path.Combine(a.LocalRoot, "reset");
            CloudFiles.CfCreatePlaceholders(a.LocalRoot, "reset", (r.Rev!, r.Hash!, r.Size), DateTimeOffset.UtcNow);
            await host.Root(a, new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), await host.ReadRoots(a,default), default, download: true);
            Check.Require(SyncRoot.Binding(a) == null && File.ReadAllBytes(file).SequenceEqual(new byte[]{4}) && !(await host.List(default)).Single(p => p.Id == a.Id).FirstSyncDone, "First-sync reset discarded a pointer before materializing it");
            await f.Call(0, "resume", "--pair", a.Id); await HostWaits.Idle(f.Host,a.Id);
            Check.Require(SyncRoot.Binding(a) == true, "Reset did not bind again");
        } finally { await CleanRoots(f); }
    }

    private static async Task OpenDuringActivityDenial()
    {
        var clock = new FakeTimeProvider();
        await using var f = new HostContractChecks.Fixture(registerShellRoots: true, clock: clock);
        await f.Start(); var pair = await f.AddPaused("online");
        try {
            byte[] bytes = [1, 2]; var rev = f.Cloud.User.Create("/online/body", bytes);
            CloudFiles.Register(pair);
            CloudFiles.CfCreatePlaceholders(pair.LocalRoot, "body", (rev.Rev!, rev.Hash!, rev.Size), DateTimeOffset.UtcNow);
            var path = Path.Combine(pair.LocalRoot, "body");
            Directory.CreateDirectory(f.LogFolder);
            var acl = TestDoubles.AclFixture.Deny(f.LogFolder, (uint)System.Security.AccessControl.FileSystemRights.CreateFiles);
            try {
                await f.Host.Pause(pair, false, default);
                await HostWaits.Until("Activity is refused", () => f.Host.Loop(pair.Id)?.Activity?.WaitReason == Text.Get(TextKey.WaitActivityWrite));
                Check.Require(f.Host.CurrentLog(pair.Id)?.LastFailure is UnauthorizedAccessException && LocalFacts.IsPointer(LocalStat.Read(path)) &&
                    File.ReadAllBytes(path).SequenceEqual(bytes) && !LocalFacts.IsPointer(LocalStat.Read(path)) &&
                    File.ReadAllBytes(path).SequenceEqual(bytes) && f.Host.Progress(pair.Id) is { LastRepairEnd: null },
                    "Waiting for Activity refused a cold or warm open, or started a scan");
            } finally { TestDoubles.AclFixture.Restore(f.LogFolder, acl); }
        } finally { await CleanRoots(f); }
    }

    private static async Task KeepDuringTurn()
    {
        Probe? probe = null;
        await using var f = new HostContractChecks.Fixture(cloud => probe = new Probe(cloud), registerShellRoots: true);
        await f.Start(); var pair = await f.AddPaused("keep");
        try {
            byte[] bytes = [1, 3, 5]; var rev = f.Cloud.User.Create("/keep/body", bytes);
            await f.Host.Rules(pair, r => r with { NewFilesOnlineOnly = true }, default);
            await f.Call(0, "resume"); await HostWaits.Idle(f.Host,pair.Id); await f.Call(0, "pause", "--pair", pair.Id);
            string path = Path.Combine(pair.LocalRoot, "body");
            Check.Require(LocalFacts.IsOnlineOnlyAttributes(LocalStat.Read(path)!.Cloud), "Fixture did not place the initial pointer");
            // Crash after unregister and before row deletion: restart with the old rows and no root.
            await f.Host.DetachAccount([pair], pair.ConnectionId); CloudFiles.Unregister(pair.Id);
            Check.Require(!File.Exists(path), "Fixture did not lose the unopened name");
            await f.Call(0, "resume", "--pair", pair.Id); await HostWaits.Idle(f.Host,pair.Id);
            Check.Require(SyncRoot.Binding(pair) == true && LocalFacts.IsOnlineOnlyAttributes(LocalStat.Read(path)!.Cloud) &&
                (await f.Cloud.ReadOneAsync("/keep/body", default)).Facts == rev, "Unbound pair did not restore the pointer on restart");
            var stale = pair with { Name = "Old label" };
            CloudFiles.Register(stale); CheckLabel(stale);
            await f.Call(0, "resume", "--pair", pair.Id); CheckLabel(stale);
            var listings = probe!.Lists;
            await f.Call(0, "pairs", "explorer-icon", "--pair", pair.Id, "--choice", "dropbox");
            CheckLabel(pair);
            Check.Require(SyncRoot.Binding(pair) == true && LocalFacts.IsOnlineOnlyAttributes(LocalStat.Read(path)!.Cloud), "Icon save disturbed a connected cold file");
            var fetch = probe.Hold(nameof(IRemoteReader.DownloadAsync));
            f.Host.Bindings.Pin(pair, "body", true);
            try { Check.Require(await HostWaits.FromPair(f.Host, pair.Id, "Keep fetched the file", fetch.Entered.Task) == "/keep/body" && f.Host.Progress(pair.Id)?.Phase == PairPhase.Acting, "Keep did not dispatch fetch during its turn"); }
            finally { fetch.Release.TrySetResult(); }
            await HostWaits.Idle(f.Host,pair.Id); Check.Require(!LocalFacts.IsOnlineOnlyAttributes(LocalStat.Read(path)!.Cloud) && File.ReadAllBytes(path).SequenceEqual(bytes), "Keep did not finish with its callback's bytes");
            Check.Require(probe.Lists == listings, "Changing the Explorer icon started a Repair");
        } finally { await CleanRoots(f); }
    }

    /// <summary>The fake account with calls that a check holds: a held call reports its path and goes on when it is released.</summary>
    internal sealed class Probe(FakeDropbox cloud) : IRemoteReader
    {
        internal sealed record Barrier(TaskCompletionSource<string> Entered, TaskCompletionSource Release);
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Barrier> held = new();
        internal Barrier Hold(string call) => held[call] = new(new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously));
        private async Task Pass(string call, string path, CancellationToken ct)
        {
            if (held.TryRemove(call, out var barrier)) { barrier.Entered.SetResult(path); await barrier.Release.Task.WaitAsync(ct); }
        }
        /// <summary>Acts while a paused pair runs and has not come to its first turn, so that nothing but the act changes its rows. Then the pair is paused again.
        /// The act itself starts the pair, unless it is <paramref name="started"/> before and stands still at its opening: then only the act announces changes.</summary>
        internal async Task<T> BeforeFirstTurn<T>(HostContractChecks.Fixture f, string id, Func<Task<T>> act, bool started = false)
        {
            var opening = Hold(nameof(RootIdAsync));
            Task<string> Opened() => HostWaits.FromPair(f.Host, id, "the pair opened its session", opening.Entered.Task);
            if (started) { await f.Host.Pause(await f.Host.Pair(id, default), false, default); await Opened(); }
            else await f.Host.Store!.Pairs.SetPausedAsync([id], false, default);
            var answer = await act();
            await Opened();
            await f.Host.Pause(await f.Host.Pair(id, default), true, default);
            return answer;
        }
        internal int Lists;
        public string Provider => cloud.Provider;
        public IRemoteReader ForObserver() => this;
        public (TimeSpan Offset, TimeSpan Uncertainty)? Clock => cloud.Clock;
        public async Task<(string FolderId, string NamespaceId)> RootIdAsync(string path, CancellationToken ct) {
            var root = await cloud.RootIdAsync(path, ct);
            await Pass(nameof(RootIdAsync), path, ct); // Held after the read: its caller goes on with facts that may be out of date.
            return root;
        }
        public async Task<RemoteSeen> ReadOneAsync(string path, CancellationToken ct) { await Pass(nameof(ReadOneAsync),path,ct); return await cloud.ReadOneAsync(path,ct); }
        public async IAsyncEnumerable<RemotePage> ListAsync(string path, bool deleted, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) {
            Interlocked.Increment(ref Lists); await Pass(nameof(ListAsync),path,ct); await foreach (var page in cloud.ListAsync(path,deleted,ct)) yield return page;
        }
        public async IAsyncEnumerable<RemotePage> ChildrenAsync(string path, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool retry = true) {
            await Pass(nameof(ChildrenAsync),path,ct); await foreach (var page in cloud.ChildrenAsync(path,ct,retry)) yield return page;
        }
        public Task<RemotePage> ContinueAsync(string cursor,CancellationToken ct,bool retry=true) => cloud.ContinueAsync(cursor,ct,retry);
        public Task<bool> WaitForChangeAsync(string cursor,CancellationToken ct) => cloud.WaitForChangeAsync(cursor,ct);
        public Task<DeletionRecord?> LastDeletionAsync(string path,CancellationToken ct) => cloud.LastDeletionAsync(path,ct);
        public async Task<Stream> DownloadAsync(string path,string rev,CancellationToken ct) { await Pass(nameof(DownloadAsync),path,ct); return await cloud.DownloadAsync(path,rev,ct); }
        public IContentHash NewHash() => cloud.NewHash();
    }
}
