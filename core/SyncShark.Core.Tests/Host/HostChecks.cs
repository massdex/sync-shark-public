using SyncShark.Cases.Tests.Convergence;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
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
        await FolderGoneAtStart(TextKey.FailRootChanged, TextKey.FailRootChanged);
        await FolderGoneAtStart(TextKey.RootLocalNoWatchLeft, TextKey.LocalRootMissing);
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
        if (PlaceholdersChecks.RegistrationAvailable(Path.GetTempPath(), nameof(RenameNotSent)))
            await Check.All(
                new("RenameNotSentWithTheLink", () => RenameNotSent(linkEnded: false, "body", "renamed", "body")),
                new("RenameNotSentWithoutTheLink", () => RenameNotSent(linkEnded: true, "body", "renamed", "body")),
                new("MoveNotSentWithoutTheLink", () => RenameNotSent(linkEnded: true, "body", "Inner/moved", "body", "Inner/other")),
                new("FolderNotSentWithTheLink", () => RenameNotSent(linkEnded: false, "Inner", "Renamed", "Inner/one", "Inner/two")),
                new("FolderNotSentWithoutTheLink", () => RenameNotSent(linkEnded: true, "Inner", "Renamed", "Inner/one", "Inner/two")),
                new("RenameNotSentLinkLostTwice", () => RenameNotSent(linkEnded: true, "body", "renamed", ["body", "kept"], stopped: true)),
                new(nameof(DeletionNotSentWithoutTheLink), DeletionNotSentWithoutTheLink),
                new(nameof(LeftOutWithoutTheLink), () => LeftOutWithoutTheLink(syncedMeanwhile: false)),
                new("SyncedAgainWhileRestoring", () => LeftOutWithoutTheLink(syncedMeanwhile: true)),
                new(nameof(StopWhileRestoring), StopWhileRestoring),
                new(nameof(ReplacedAfterPlacing), ReplacedAfterPlacing),
                new(nameof(RenamedInPortions), RenamedInPortions),
                new(nameof(StopBetweenSaves), StopBetweenSaves),
                new(nameof(RestoreStatements), RestoreStatements),
                new(nameof(StopWhileRemoving), StopWhileRemoving),
                new(nameof(LinkOfAnotherPair), LinkOfAnotherPair),
                new("SavedPairAtTheFolder", () => SavedPairNear(pair => pair.LocalRoot)),
                new("SavedPairInsideTheFolder", () => SavedPairNear(pair => Path.Combine(pair.LocalRoot, "Inner"))),
                new("SavedPairAroundTheFolder", () => SavedPairNear(pair => Path.GetDirectoryName(pair.LocalRoot)!)),
                new(nameof(LinkThatWindowsKeeps), LinkThatWindowsKeeps),
                new(nameof(FolderOfTheRemovedPairGone), FolderOfTheRemovedPairGone),
                new(nameof(NoLinkLeft), NoLinkLeft),
                new(nameof(LinkEndedButStillNoted), LinkEndedButStillNoted));
    }

    // A missing folder replaces a local watch failure, never a notice about the Dropbox folder.
    private static async Task FolderGoneAtStart(TextKey prior, TextKey expected)
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var pair = await f.AddPaused("Pair A"); var away = pair.LocalRoot + ".away";
        await f.Host.Store!.Pairs.SetPairErrorAsync(pair.Id, prior.ToString(), default);
        await f.Host.Store.Pairs.SetPausedAsync([pair.Id], false, default);
        Directory.Move(pair.LocalRoot, away);
        try {
            await f.Restart();
            await HostWaits.Until("the pair waited to read its folder again", () => f.Host.Loop(pair.Id)?.Activity?.Kind == PairActivityKind.WaitForRetry);
            var shown = f.Host.Store!.Pairs.Find(pair.Id)!.LastError;
            Check.Require(shown == expected.ToString(), $"Missing folder after {prior}: expected {expected}, got {shown ?? "no notice"}");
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
        await using var f = new HostContractChecks.Fixture(observe: (root, store) => { readers.Add(root); return new VolumeFeed(root, store, new SyncShark.Host.DiagnosticLog(), journal); });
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

    /// <summary>A running pair whose files are online-only.</summary>
    private static async Task<PairDef> OnlineOnlyPair(HostContractChecks.Fixture f, params string[] files)
    {
        var pair = await f.AddPaused("Pair A");
        foreach (var folder in files.Select(PathNames.Folder).Where(folder => folder.Length != 0).Distinct()) f.Cloud.User.CreateFolder("/Pair A/" + folder.TrimEnd('/'));
        foreach (var file in files) f.Cloud.User.Create("/Pair A/" + file, [1, 2]);
        await f.Host.Rules(pair, r => r with { NewFilesOnlineOnly = true }, default);
        await f.Call(0, "resume");
        await HostWaits.Idle(f.Host, pair.Id);
        Check.Require(files.All(file => OnlineOnly(pair, file)), "Setup: a file is not online-only");
        return f.Host.Store!.Pairs.Find(pair.Id)!;
    }
    private static bool OnlineOnly(PairDef pair, string file) => LocalFacts.IsPointer(LocalStat.Read(Path.Combine(pair.LocalRoot, file)));

    /// <summary>The program stops right after the save that removes the pair, before anything is done to its folder. The host of the fixture is stopped then.</summary>
    private static async Task StopInRemoval(HostContractChecks.Fixture f, PairDef pair)
    {
        await f.Stop();
        var removing = false;
        var host = new SyncShark.Host.Host(_ => Task.FromResult<(IRemoteReader, IRemoteWriter, IAccountFiles?)>((f.Cloud, f.Cloud, null)), f.Host.LocalFiles, HostContractChecks.Fixture.Observe)
        {
            PublishTopology = _ =>
            {
                if (removing) throw new InvalidOperationException("The program stops here");
            }
        };
        host.Attach(await SyncShark.Core.Store.Db.OpenAsync(f.PathToStore, host.LocalFiles, default), null, f.PathToStore, f.LogFolder, () => { });
        await host.StartAsync(default);
        removing = true;
        var stopped = false;
        try { await host.Remove(pair.Id, OptionKeys.NowValue, default); }
        catch (InvalidOperationException) { stopped = true; }
        var left = await host.List(default);
        await host.StopAsync(default);
        Check.Require(stopped && left.All(p => p.Id != pair.Id), "Setup: the removal was not stopped after its save");
    }

    /// <summary>A pair with an online-only file and one with contents, whose removal was stopped with the link still there.</summary>
    private static async Task LeftLinked(Func<HostContractChecks.Fixture, PairDef, Task> work)
    {
        await using var f = new HostContractChecks.Fixture(registerShellRoots: true);
        await f.Start();
        var pair = await OnlineOnlyPair(f, "body");
        try {
            Write(pair, "kept");
            await InDropbox(f, pair, "kept");
            await HostWaits.Idle(f.Host, pair.Id);
            await StopInRemoval(f, pair);
            Check.Require(SyncRoot.Binding(pair) == true && OnlineOnly(pair, "body") && !OnlineOnly(pair, "kept"), "Setup: the link or a file went with the stopped removal");
            await work(f, pair);
        } finally {
            await CleanRoots(f);
            if (SyncRoot.Binding(pair) == true) CloudFiles.Unregister(pair.Id);
        }
    }
    /// <summary>The removed pairs whose link is still to be ended, as the closed or open database has them.</summary>
    private static long LinksLeft(HostContractChecks.Fixture f)
    {
        using var database = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={f.PathToStore};Pooling=False");
        database.Open();
        using var count = database.CreateCommand();
        count.CommandText = "SELECT count(*) FROM removed_link";
        return (long)count.ExecuteScalar()!;
    }

    // The program stops right after the save that removes a pair. Notices a folder that Windows still counts as linked after the next start, so that it cannot
    // be paired again, a file with contents that goes with the link, and anything that the start changes in Dropbox.
    private static Task StopWhileRemoving() => LeftLinked(async (f, pair) =>
    {
        HashSet<(string, RemoteFacts?)> Dropbox() => [.. f.Cloud.Snapshot("/Pair A").Entries.Select(e => (e.Path, e.Facts))];
        var before = Dropbox();
        await f.Restart();
        var (linked, files, dropbox) = (SyncRoot.Binding(pair), PcFiles(pair), Dropbox());
        var again = await f.Bound(pair with { Id = ResourceNames.NewId(), LastError = null, Rules = new([], [], FirstSyncs: [new("", FirstRunPolicy.NewestWins, OneSidePolicy.CopyOnly)]) });
        await f.Host.Add(again, default);
        PairDef Added() => f.Host.Store!.Pairs.Find(again.Id)!;
        await HostWaits.Until("the folder paired again is idle or refused", () => Added().LastError != null || f.Host.Progress(again.Id)?.Phase == PairPhase.Idle);
        Check.Require(Added().LastError == null && SyncRoot.Binding(again) == true, $"The folder of the removed pair cannot be paired again: {Added().LastError}");
        Check.Require(linked == null && files.SetEquals(["kept"]) && File.ReadAllText(Path.Combine(pair.LocalRoot, "kept")) == "kept", $"After the start the link is {linked} and the PC has: {string.Join(", ", files)}");
        Check.Require(before.Count >= 2 && dropbox.SetEquals(before) && Dropbox().SetEquals(before), "The end of the link changed Dropbox");
        Check.Require(LinksLeft(f) == 0, "The ended link is still to be ended");
    });

    // Another pair has linked the folder since. Notices a start that ends the link of that pair, or that asks about ours for ever.
    private static Task LinkOfAnotherPair() => LeftLinked(async (f, pair) =>
    {
        Check.Require(LinksLeft(f) == 1, "The stopped removal did not leave its row");
        CloudFiles.Unregister(pair.Id);
        var other = pair with { Id = ResourceNames.NewId() };
        CloudFiles.Register(other);
        try {
            await f.Restart();
            Check.Require(SyncRoot.Binding(other) == true, "The start ended the link of another pair");
            Check.Require(LinksLeft(f) == 0, "A link that is gone is still to be ended");
        } finally { CloudFiles.Unregister(other.Id); }
    });

    // A saved pair has the same folder, or one inside or around it. Notices a link that is ended under that pair, and one that is forgotten because of it.
    private static Task SavedPairNear(Func<PairDef, string> place) => LeftLinked(async (f, pair) =>
    {
        var saved = pair with { Id = ResourceNames.NewId(), Name = "Pair B", LocalRoot = Directory.CreateDirectory(place(pair)).FullName, RemoteRoot = "/Pair B", Rules = new([], [], Paused: true) };
        await using (var db = await SyncShark.Core.Store.Db.OpenAsync(f.PathToStore, f.Host.LocalFiles, default)) await db.Pairs.AddAsync(saved, default);
        await f.Restart();
        Check.Require(SyncRoot.Binding(pair) == true && OnlineOnly(pair, "body") && LinksLeft(f) == 1, "The start ended or forgot the link beside a saved pair");
        await f.Host.Remove(saved.Id, null, default);
        await f.Restart();
        Check.Require(SyncRoot.Binding(pair) == null && LinksLeft(f) == 0, "The link stayed when no saved pair was near it any more");
    });

    // Windows refuses to end the link while another program is connected to it. Notices a refusal that keeps the program or a pair from starting, that is
    // tried or told twice, and a link that a later start no longer ends.
    private static Task LinkThatWindowsKeeps() => LeftLinked(async (f, pair) =>
    {
        var log = f.Folder.CreateSubdirectory("App").FullName;
        var connection = CloudFiles.CfConnectSyncRoot(pair.LocalRoot, (_, _, _, _, _) => { }, _ => { }, new DiagnosticLog());
        try {
            using (LogFiles.OpenApp(log))
            {
                await f.Restart();
                var other = await f.Add("Pair B");
                await HostWaits.Idle(f.Host, other.Id);
                Check.Require(SyncRoot.Binding(pair) == true && LinksLeft(f) == 1, "Setup: Windows ended the link of a connected folder");
                var told = RunLogChecks.ProcessLines(log).Where(line => line.Contains("EndRemovedLinks", StringComparison.Ordinal)).ToArray();
                Check.Require(told is [var line] && line.Contains(pair.Id, StringComparison.Ordinal), "The log says of the refusal: " + string.Join("; ", told));
            }
        } finally { CloudFiles.CfDisconnectSyncRoot(connection); }
        await f.Restart();
        Check.Require(SyncRoot.Binding(pair) == null && LinksLeft(f) == 0, "A later start did not end the link");
    });

    // Notices a start that fails, or that asks for ever, because the folder of the removed pair is gone.
    private static Task FolderOfTheRemovedPairGone() => LeftLinked(async (f, pair) =>
    {
        Directory.Delete(pair.LocalRoot, true);
        try {
            await f.Restart();
            Check.Require(f.Host.StartupState == HostInfo.Ready && LinksLeft(f) == 0, "The link of a folder that is gone is still to be ended");
        } finally {
            Directory.CreateDirectory(pair.LocalRoot);
            CloudFiles.Unregister(pair.Id);
        }
    });

    // Notices an ordinary removal that leaves a link to be ended, one that writes about a link where there was none, and a stopped one that notes such a link.
    private static async Task NoLinkLeft()
    {
        await using (var f = new HostContractChecks.Fixture(registerShellRoots: true))
        {
            await f.Start();
            var pair = await OnlineOnlyPair(f, "body");
            await f.Host.Remove(pair.Id, OptionKeys.NowValue, default);
            Check.Require(SyncRoot.Binding(pair) == null && LinksLeft(f) == 0, "An ordinary removal left its link or its row");
        }
        await using var plain = new HostContractChecks.Fixture();
        await plain.Start();
        var removed = await plain.AddPaused("Pair A");
        var written = new System.Collections.Concurrent.ConcurrentQueue<string>();
        void Heard(string sql)
        {
            if (sql.Contains("removed_link", StringComparison.Ordinal)) written.Enqueue(sql);
        }
        await Harness.SqlTrace.TraceOpened(Heard, () => plain.Host.Remove(removed.Id, null, default));
        Check.Require(plain.Host.Store!.Pairs.Find(removed.Id) == null && written.IsEmpty, "The removal of a pair without a link was not done, or wrote about one: " + string.Join("; ", written));
        var unlinked = await plain.AddPaused("Pair B");
        await StopInRemoval(plain, unlinked);
        Check.Require(SyncRoot.Binding(unlinked) == null && LinksLeft(plain) == 0, "A pair without a link left a row");
        await plain.Restart();
    }

    // The link has ended, but the save that forgets it fails. Notices a removal that is done and told as failed, and a later start that keeps asking for the link.
    private static async Task LinkEndedButStillNoted()
    {
        await using var f = new HostContractChecks.Fixture(registerShellRoots: true);
        await f.Start();
        var pair = await OnlineOnlyPair(f, "body");
        Store.SettingsFileChecks.Raw(f.Host.Store!, "CREATE TRIGGER refuse BEFORE DELETE ON removed_link BEGIN SELECT RAISE(ABORT,'refused'); END");
        var said = await f.Call(0, "pairs", "remove", "--pair", pair.Id, "--choice", OptionKeys.NowValue);
        Check.Require(said.TrimEnd() == Text.Get(TextKey.ResultPairRemoved, (TextArg.Pair, pair.Name)), "The removal says: " + said);
        Check.Require((await f.Host.List(default)).Count == 0 && SyncRoot.Binding(pair) == null && LinksLeft(f) == 1, "Setup: the pair or its link stayed, or the save did not fail");
        Store.SettingsFileChecks.Raw(f.Host.Store!, "DROP TRIGGER refuse");
        await f.Restart();
        Check.Require(LinksLeft(f) == 0, "The next start did not forget the ended link");
    }

    /// <summary>The files that Dropbox has now, with their numbers.</summary>
    private static Dictionary<string, string> InDropbox(HostContractChecks.Fixture f) => f.Cloud.Snapshot("/Pair A").Entries
        .Where(e => e.Facts is { IsFolder: false }).ToDictionary(e => PathNames.RelativeUnderDropboxRoot("/Pair A", e.Path)!, e => e.Facts!.Id);

    // Dropbox refuses the change once, and the pair is paused before it can be sent again. Then the pair starts again, with its link or after Windows lost it.
    private static async Task ChangeNotSent(HostContractChecks.Fixture f, PairDef pair, string call, bool linkEnded, Func<Task> change, Func<Task>? between = null)
    {
        const int refusals = 5; // The pair is paused after the first; the others only keep a quick retry from sending the change.
        for (var i = 1; i <= refusals; i++) f.Cloud.Faults.Add(new(call, 0, i, FaultKind.LostBeforeWrite));
        var before = InDropbox(f);
        await change();
        await HostWaits.Until("the change was refused once", () => f.Cloud.Faults.PendingCount < refusals);
        await f.Call(0, "pause", "--pair", pair.Id);
        Check.Require(f.Cloud.Faults.PendingCount != 0 && InDropbox(f).ToHashSet().SetEquals(before), "Setup: the change reached Dropbox");
        while (f.Cloud.Faults.Begin(call) <= refusals) { } // The refusals that are left are passed.
        if (between != null) await between();
        await Reopen(f, pair, linkEnded);
    }
    private static async Task Reopen(HostContractChecks.Fixture f, PairDef pair, bool linkEnded)
    {
        await f.Host.DetachAccount([pair], pair.ConnectionId);
        if (linkEnded) LoseLink(pair);
        await f.Call(0, "resume", "--pair", pair.Id);
        await HostWaits.Idle(f.Host, pair.Id);
    }
    private static void LoseLink(PairDef pair)
    {
        CloudFiles.Unregister(pair.Id);
        Check.Require(PcFiles(pair).Count == 0, "Setup: the online-only names did not go with the link");
    }

    // Windows loses the link of the paused pair, and its files are put back as at a start. Something happens right after the first save of the results.
    private static async Task RestoreThen(HostContractChecks.Fixture f, PairDef pair, Func<Task> work)
    {
        await f.Host.DetachAccount([pair], pair.ConnectionId);
        LoseLink(pair);
        CloudFiles.Register(pair);
        var db = f.Host.Store!;
        var saves = 0;
        async Task Then(Task record)
        {
            await record;
            await work();
        }
        var store = Loop.BusyPairEndCheck.Told.Of(db.Base, (name, _, real) =>
            name == nameof(SyncShark.Core.Store.IBaseStore.RecordAsync) && saves++ == 0 ? Then((Task)real()!) : real());
        SyncShark.Core.Act.Actor actor = new(pair, () => new(db.Pairs.Find(pair.Id)!, DriveType.Fixed), db.Observed, store, PcUser.Device(), f.Cloud, f.Cloud,
            SettingsParser.Load(), new DiagnosticLog(), TimeProvider.System, () => { }, null);
        await actor.RestoreAsync(default);
    }

    // An online-only item has a new name on the PC that Dropbox does not have yet when Windows loses the link of the pair. Notices a file that the next start
    // deletes in Dropbox or gives its old name back, because its name went with the link. With the link kept the new name is sent. Stopped: the program
    // stops when the restoring has saved its results and nothing is listed yet, and Windows loses the link once more.
    private static Task RenameNotSent(bool linkEnded, string from, string to, params string[] files) => RenameNotSent(linkEnded, from, to, files, stopped: false);
    private static async Task RenameNotSent(bool linkEnded, string from, string to, string[] files, bool stopped)
    {
        await using var f = new HostContractChecks.Fixture(registerShellRoots: true);
        await f.Start();
        try {
            var pair = await OnlineOnlyPair(f, files);
            async Task Stop()
            {
                var saved = false;
                try { await RestoreThen(f, pair, () => throw new OperationCanceledException()); }
                catch (OperationCanceledException) { saved = true; }
                Check.Require(saved && PcFiles(pair).Count == files.Length, "Setup: the restoring did not stop after its save");
            }
            string Renamed(string file) => file == from ? to : file.StartsWith(from + "/", StringComparison.Ordinal) ? to + file[from.Length..] : file;
            var expected = InDropbox(f).ToDictionary(e => Renamed(e.Key), e => e.Value);
            await ChangeNotSent(f, pair, nameof(IRemoteWriter.MoveAsync), linkEnded, () => Move(Path.Combine(pair.LocalRoot, from), Path.Combine(pair.LocalRoot, to)), stopped ? Stop : null);
            var id = expected.Values.ToHashSet();
            await HostWaits.Until("the new name was sent or a file is gone in Dropbox", () => InDropbox(f) is var now && (now.ToHashSet().SetEquals(expected) || !now.Values.ToHashSet().SetEquals(id)));
            await HostWaits.Idle(f.Host, pair.Id);
            var left = InDropbox(f);
            Check.Require(left.ToHashSet().SetEquals(expected), "Dropbox has other files after the start: " + string.Join(", ", left.Keys));
            Check.Require(expected.Keys.All(file => OnlineOnly(pair, file)) && PcFiles(pair).SetEquals(expected.Keys), "The PC has other files after the start: " + string.Join(", ", PcFiles(pair)));
        } finally { await CleanRoots(f); }
    }
    // The running pair can still have a folder open that it has just read; Windows refuses its new name until then.
    private static Task Move(string from, string to) => HostWaits.Until("Windows took the new name", () =>
    {
        try { Directory.Move(from, to); }
        catch (IOException) { return false; }
        return true;
    });
    private static HashSet<string> PcFiles(PairDef pair) =>
        [.. Directory.EnumerateFiles(pair.LocalRoot, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(pair.LocalRoot, file).Replace('\\', '/'))];

    // The user deleted an online-only file while the link stood. Notices a deletion that the restoring takes back, or one that takes another file along.
    private static async Task DeletionNotSentWithoutTheLink()
    {
        await using var f = new HostContractChecks.Fixture(registerShellRoots: true);
        await f.Start();
        try {
            var pair = await OnlineOnlyPair(f, "body", "kept");
            await ChangeNotSent(f, pair, nameof(IRemoteWriter.DeleteAsync), linkEnded: true, () =>
            {
                File.Delete(Path.Combine(pair.LocalRoot, "body"));
                return Task.CompletedTask;
            });
            await HostWaits.Until("the deletion was sent", () => !InDropbox(f).ContainsKey("body"));
            await HostWaits.Idle(f.Host, pair.Id);
            Check.Require(InDropbox(f).Keys.SequenceEqual(["kept"]) && OnlineOnly(pair, "kept") && PcFiles(pair).SetEquals(["kept"]), "The start changed the file that was not deleted");
        } finally { await CleanRoots(f); }
    }

    // A folder with an online-only file is left out, then Windows loses the link. Notices a file that comes back on the PC, and one that syncing the folder
    // again deletes in Dropbox because the lost name reads as a deletion; also when the user syncs it again between two saves of the restoring.
    private static async Task LeftOutWithoutTheLink(bool syncedMeanwhile)
    {
        await using var f = new HostContractChecks.Fixture(registerShellRoots: true);
        await f.Start();
        try {
            var pair = await OnlineOnlyPair(f, "Inner/body", "kept");
            var before = InDropbox(f);
            Task Save(string state) => new FolderStatesSave(f.Host).SaveFolders(f.Host.Store!.Pairs.Find(pair.Id)!, [new("Inner", state, null, FolderStateChange.Respect)], false, default);
            await Save(FolderStateChange.NotSynced);
            await HostWaits.Idle(f.Host, pair.Id);
            Check.Require(f.Host.Store!.Pairs.Find(pair.Id, PathNames.Key("Inner/body")) is { Base: not null } && OnlineOnly(pair, "Inner/body"), "Setup: the left-out file lost its record or its name");
            await f.Call(0, "pause", "--pair", pair.Id);
            var saved = false;
            if (syncedMeanwhile) await RestoreThen(f, pair, async () =>
            {
                await Save(FolderStateChange.Synced);
                saved = true;
            });
            // The start that put the files back goes on: the position from before is kept, so that no second restoring hides what the first one did.
            await Reopen(f, pair, linkEnded: !syncedMeanwhile);
            Check.Require(saved == syncedMeanwhile, "Setup: the folder was not synced again between the two saves");
            if (!syncedMeanwhile)
            {
                Check.Require(PcFiles(pair).SetEquals(["kept"]) && OnlineOnly(pair, "kept"), "The PC has other files after the start: " + string.Join(", ", PcFiles(pair)));
                await Save(FolderStateChange.Synced);
            }
            await HostWaits.Until("the folder synced again", () => f.Host.Store!.Pairs.Find(pair.Id)!.Rules.FirstSyncs.Count == 0);
            await HostWaits.Idle(f.Host, pair.Id);
            Check.Require(InDropbox(f).ToHashSet().SetEquals(before) && OnlineOnly(pair, "Inner/body"), "Syncing the folder again deleted the file in Dropbox or left it away from the PC; in Dropbox: " + string.Join(", ", InDropbox(f).Keys));
        } finally { await CleanRoots(f); }
    }

    /// <summary>A linked folder whose files the store has as synced online-only files, none of which is there, with what restores them.</summary>
    private static async Task Restoring(int files, Func<SyncShark.Core.Store.Db, PairDef, SyncShark.Core.Act.Actor, Task> work, int? portion = null, Action<int>? saving = null, Action<string>? logged = null)
    {
        using var pc = new PcUser();
        var pair = LocalWalkChecks.Pair(pc.Root) with { Id = ResourceNames.NewId() };
        var folder = Directory.CreateTempSubdirectory();
        try {
            await using var db = await SyncShark.Core.Store.Db.OpenAsync(Path.Combine(folder.FullName, ResourceNames.DatabaseFile), default);
            await db.Pairs.AddAsync(pair, default);
            var numbers = Enumerable.Range(1, files).ToArray();
            await db.Observed.ApplyLocalAsync(pair.Id, [.. numbers.Select(n => new LocalSeen("file" + n, Lost(n)))], null, default);
            await db.Observed.ApplyRemoteAsync(pair.Id, [.. numbers.Select(n => new RemoteSeen("file" + n, new(false, "id" + n, "rev", new string('0', 64), 2, 1)))], null, default);
            var rows = numbers.Select(n => db.Pairs.Find(pair.Id, PathNames.Key("file" + n))!).ToArray();
            await db.Base.RecordAsync(pair.Id, [.. rows.Select(r => new SyncShark.Core.Store.Recorded(r, SyncShark.Core.Store.RecordKind.Synced, r.Local, r.Remote, null, null, 0))], default);
            var cloud = new FakeDropbox(TimeProvider.System);
            var settings = SettingsParser.Load();
            settings = settings with { StoreBatchRows = portion ?? settings.StoreBatchRows };
            var store = Loop.BusyPairEndCheck.Told.Of(db.Base, (name, args, real) =>
            {
                if (name == nameof(SyncShark.Core.Store.IBaseStore.RecordAsync)) saving?.Invoke(((IReadOnlyList<SyncShark.Core.Store.Recorded>)args[1]!).Count);
                return real();
            });
            var log = logged == null ? null : Loop.BusyPairEndCheck.Told.Of<ILog>(new DiagnosticLog(), (name, args, real) =>
            {
                if (name == nameof(ILog.Line)) logged((string)args[0]!);
                return real();
            });
            CloudFiles.Register(pair);
            try { await work(db, pair, new(pair, () => new(pair, DriveType.Fixed), db.Observed, store, PcUser.Device(), cloud, cloud, settings, new DiagnosticLog(), TimeProvider.System, () => { }, log)); }
            finally { CloudFiles.Unregister(pair.Id); }
        } finally { folder.Delete(true); }
    }
    private static LocalFacts Lost(long number) => new(false, number, 2, DateTime.UnixEpoch.Ticks, FileAttributes.ReparsePoint | FileAttributes.Offline);

    // Counts what the restoring asks of the store. Notices a statement for each file that has nothing waiting.
    private static async Task RestoreStatements()
    {
        const int few = 10, many = 1000; // Two sizes far enough apart that one statement for each row shows.
        var counted = new List<int>();
        foreach (var files in new[] { few, many })
            await Restoring(files, async (_, pair, actor) =>
            {
                var statements = 0;
                await Harness.SqlTrace.TraceOpened(sql => { if (sql.Contains("item", StringComparison.Ordinal)) Interlocked.Increment(ref statements); }, () => actor.RestoreAsync(default));
                Check.Require(PcFiles(pair).Count == files, "Setup: not every file was put back");
                counted.Add(statements);
            });
        Console.WriteLine($"Statements of the restoring: {counted[0]} for {few} online-only files, {counted[1]} for {many}");
        Check.Require(counted[0] > 0 && counted[0] == counted[1], "The restoring asks the store again for each file that has nothing waiting");
    }

    // Every file has a new name on the PC that Dropbox does not have.
    private static Task RenameAll(SyncShark.Core.Store.Db db, PairDef pair, int files) =>
        db.Observed.ApplyLocalAsync(pair.Id, [.. Enumerable.Range(1, files).SelectMany(n => new LocalSeen[] { new("file" + n, null), new("Moved" + n, Lost(n)) })], null, default);
    private const int ResultsOfAFile = 2; // One for the old name of a renamed file and one for the new.
    private static int Following(SyncShark.Core.Store.Db db, PairDef pair, int files) => Enumerable.Range(1, files).Count(n =>
        LocalStat.Read(Path.Combine(pair.LocalRoot, "Moved" + n)) is { } there && db.Pairs.Find(pair.Id, PathNames.Key("file" + n))!.Base?.LocalFileId == there.FileId);

    // Counts what the restoring of renamed files holds and saves. Notices results that are held until the end, a save that has nothing to do, and a file
    // that is saved twice or not at all because the rows are still being read while a portion is saved.
    private static async Task RenamedInPortions()
    {
        const int few = 10, many = 1000; // Two sizes far enough apart that holding every result shows; the smaller one is also a portion that both fill.
        foreach (var portion in new[] { SettingsParser.Load().StoreBatchRows, few })
            foreach (var files in new[] { few, many })
            {
                var held = new List<int>();
                var commits = 0;
                await Restoring(files, async (db, pair, actor) =>
                {
                    await RenameAll(db, pair, files);
                    await Harness.SqlTrace.TraceOpened(sql => { if (sql.StartsWith("COMMIT", StringComparison.Ordinal)) Interlocked.Increment(ref commits); }, () => actor.RestoreAsync(default));
                    Check.Require(PcFiles(pair).Count == files && Following(db, pair, files) == files, "Not every renamed file was put back with its record");
                }, portion, held.Add);
                Console.WriteLine($"Restoring {files} renamed files in portions of {portion}: {held.Max()} results held at most, {commits} commits");
                Check.Require(held.Sum() == files * ResultsOfAFile && held.Max() == Math.Min(files * ResultsOfAFile, portion), $"The restoring holds {held.Max()} results of {held.Sum()} for {files} files");
                Check.Require(commits == held.Count && commits == (files * ResultsOfAFile + portion - 1) / portion, $"The restoring of {files} files commits {commits} times");
            }
    }

    // The program stops between two saves. Notices a file that the next start does not go on with, or whose record it changes again.
    private static async Task StopBetweenSaves()
    {
        const int files = 3, portion = 2;
        var saves = 0;
        await Restoring(files, async (db, pair, actor) =>
        {
            await RenameAll(db, pair, files);
            var stopped = false;
            try { await actor.RestoreAsync(default); }
            catch (OperationCanceledException) { stopped = true; }
            Check.Require(stopped && Following(db, pair, files) == portion / ResultsOfAFile, "The first portion was not saved before the stop");
            await actor.RestoreAsync(default);
            Check.Require(Following(db, pair, files) == files && PcFiles(pair).Count == files, "The next start did not go on with the rest");
        }, portion, _ =>
        {
            saves++;
            if (saves == 2) throw new OperationCanceledException();
        });
    }

    // The program stops when a file with a new name was put back and its record not yet written; or another file has the new name by then, also an
    // online-only one. Notices a record that does not tell of the move after the next start, and one that takes the other file for the moved one.
    private static Task StopWhileRestoring() => Restoring(3, async (db, pair, actor) =>
    {
        ItemRow Old(int n) => db.Pairs.Find(pair.Id, PathNames.Key("file" + n))!;
        await db.Observed.ApplyLocalAsync(pair.Id, [new("file1", null), new("Moved", Lost(1)), new("file2", null), new("Taken", Lost(2)), new("file3", null), new("Online", Lost(3))], null, default);
        var (first, second, third) = (Old(1), Old(2), Old(3));
        CloudFiles.CfCreatePlaceholders(pair.LocalRoot, "Moved", (first.Base!.RemoteRev!, first.Base.RemoteHash!, 2), DateTimeOffset.UnixEpoch);
        File.WriteAllText(Path.Combine(pair.LocalRoot, "Taken"), "another file");
        CloudFiles.CfCreatePlaceholders(pair.LocalRoot, "Online", ("another", third.Base!.RemoteHash!, 2), DateTimeOffset.UnixEpoch);
        await actor.RestoreAsync(default);
        var there = LocalStat.Read(Path.Combine(pair.LocalRoot, "Moved"))!;
        Check.Require(Old(1) is { Local: null, Base: { } follows } && follows == first.Base with { LocalFileId = there.FileId } && Old(1).Remote == first.Remote, $"The record of the moved file does not follow it: {Old(1)}");
        Check.Require(Old(2) is { Local: null, Base: null } && Old(2).Remote == second.Remote, $"The record of the old file follows another file: {Old(2)}");
        Check.Require(Old(3) is { Local: null, Base: null } && Old(3).Remote == third.Remote, $"The record of the old file follows an online-only file of another version: {Old(3)}");
        await actor.RestoreAsync(default);
        Check.Require(Old(1).Base == first.Base with { LocalFileId = there.FileId } && PcFiles(pair).SetEquals(["Moved", "Taken", "Online"]), "A second restoring changed what the first one did");
    });

    // Right after a file was put back at its new name, another online-only file of another version takes the name. Notices a record that follows the other file.
    private static async Task ReplacedAfterPlacing()
    {
        var root = "";
        var replaced = 0;
        await Restoring(1, async (db, pair, actor) =>
        {
            root = pair.LocalRoot;
            var before = db.Pairs.Find(pair.Id, PathNames.Key("file1"))!;
            await RenameAll(db, pair, 1);
            await actor.RestoreAsync(default);
            Check.Require(replaced == 1 && PcFiles(pair).SetEquals(["Moved1", "Away"]), "Setup: no other file took the name");
            var old = db.Pairs.Find(pair.Id, PathNames.Key("file1"))!;
            Check.Require(old is { Local: null, Base: null } && old.Remote == before.Remote, $"The record of the old file follows the file that took the name: {old}");
        }, logged: line =>
        {
            if (!line.Contains("Moved1", StringComparison.Ordinal) || replaced++ != 0) return;
            File.Move(Path.Combine(root, "Moved1"), Path.Combine(root, "Away"));
            CloudFiles.CfCreatePlaceholders(root, "Moved1", ("another", new string('0', 64), 2), DateTimeOffset.UnixEpoch);
        });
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
