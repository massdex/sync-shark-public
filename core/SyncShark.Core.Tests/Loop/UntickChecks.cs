using System.Reflection;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Host;
using SyncShark.Host;
using SyncShark.Host.Presentation;
using static SyncShark.Core.Tests.Loop.ExclusionLoopChecks;
using TreeCompare = SyncShark.Cases.Tests.Convergence.TreeCompare;

namespace SyncShark.Core.Tests.Loop;

/// <summary>What an untick takes off the other side, judged by the files both sides hold afterwards. Each case runs with the PC and with Dropbox as the emptied side.</summary>
internal static class UntickChecks
{
    private static readonly byte[] Newer = [4, 5, 6, 7];

    /// <summary>Runs one case for each emptied side; the second one also when the first has failed.</summary>
    internal static Task BothWays(Func<Case, Task> check) => Check.All([.. new[] { FolderStateChange.DropboxOnly, FolderStateChange.PcOnly }.Select(state => new Check(state, () => One(state, check)))]);
    private static async Task One(string state, Func<Case, Task> check)
    {
        GatedReader? gated = null;
        var account = new FakeDropbox(TimeProvider.System);
        var writer = DispatchProxy.Create<IRemoteWriter, HeldWriter>(); var held = (HeldWriter)(object)writer; held.Account = account;
        await using var f = new HostContractChecks.Fixture(cloud => gated ??= new GatedReader(cloud), account, writer: writer);
        await f.Start();
        await check(new(f, state, () => gated ??= new GatedReader(account), held));
    }

    /// <summary>The account's writer, whose uploads wait while they are held.</summary>
    public class HeldWriter : DispatchProxy
    {
        internal IRemoteWriter Account = null!;
        internal volatile TaskCompletionSource? Hold;
        internal volatile bool Waits;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name == nameof(IRemoteWriter.UploadAsync)
            ? Upload((IReadOnlyList<UploadItem>)args![0]!, (CancellationToken)args[1]!) : method.Invoke(Account, BindingFlags.DoNotWrapExceptions, null, args, null);
        private async Task<IReadOnlyList<WriteResult>> Upload(IReadOnlyList<UploadItem> items, CancellationToken ct)
        {
            if (Hold is { } hold)
            {
                Waits = true;
                await hold.Task.WaitAsync(ct);
            }
            return await Account.UploadAsync(items, ct);
        }
    }

    /// <summary>One pair whose folders and files are unticked so that only the kept side has them.</summary>
    internal sealed class Case(HostContractChecks.Fixture f, string state, Func<GatedReader> reader, HeldWriter writer)
    {
        internal const string Name = "Untick";
        internal HostContractChecks.Fixture F => f;
        internal string State => state;
        internal GatedReader Reader => reader();
        internal bool PcEmptied => state == FolderStateChange.DropboxOnly;
        internal string Id { get; private set; } = "";
        private string pc = "";

        /// <summary>Uploads and downloads that begin now wait until they are released.</summary>
        internal void Hold()
        {
            writer.Waits = Reader.DownloadWaits = false;
            writer.Hold = Reader.DownloadHold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        /// <summary>A transfer waits at the hold, before it has opened its file.</summary>
        internal Task UnderWay() => Until(() => writer.Waits || Reader.DownloadWaits, state + ": a transfer is under way");
        internal void Release() { var hold = writer.Hold!; writer.Hold = Reader.DownloadHold = null; hold.SetResult(); }

        /// <summary>A pair that is created with F unticked on the kept side, on folders that hold these files. It takes the place of the one before it.</summary>
        internal async Task New(string oneSide, string differs, string[] emptied, string[] kept, Func<bool, string, byte[]> content)
        {
            if (Id != "")
            {
                await f.Host.Remove(Id, null, default);
                Directory.Delete(pc, true);
                f.Cloud.User.Delete("/" + Name);
            }
            pc = f.Folder.CreateSubdirectory(Name).FullName; f.Cloud.User.CreateFolder("/" + Name);
            foreach (var path in emptied) Change(true, path, content(true, path));
            foreach (var path in kept) Change(false, path, content(false, path));
            // A first sync takes two files of one size and one second for the same file.
            foreach (var path in Directory.EnumerateFiles(pc, "*", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddMinutes(-1));
            var add = new AddPair(Name, pc, "/" + Name, "account", differs, oneSide, Rows: [new("F", state)]);
            Named((FolderStates)(await PairEndpoints.Add(f.Host, add with { Preview = true }, default)).Value!);
            var added = await PairEndpoints.Add(f.Host, add, default);
            Check.Require(added.IsOk(), $"{state}: the pair was not created: {added.Status} {added.ShownReason()}");
            Id = ((PairDef)added.Value!).Id;
        }
        /// <summary>The pair gets another PC folder, with F unticked on the kept side.</summary>
        internal async Task Move(string local)
        {
            var move = new AcceptRoots(Id, OptionKeys.FirstSyncValue, OptionKeys.PcValue, FolderStateChange.Keep, Local: local, Rows: [new("F", state)]); var api = new HostApi(f.Host, f.Commands);
            Named(ApiExchange.Optional<FolderStates>(await api.Call("pair.acceptRoots", move with { Preview = true }))!);
            var moved = await api.Call("pair.acceptRoots", move);
            Check.Require(moved.IsOk(), $"{state}: the pair did not get the other folder: {moved.Status} {moved.ShownReason()}");
            pc = local;
        }
        /// <summary>The preview names F and the side it goes from.</summary>
        private void Named(FolderStates preview) => Check.Require(preview.Rows.Single() is { Path: "F" } row && row.Outcome == (PcEmptied ? FolderStateOutcome.RemovePc : FolderStateOutcome.RemoveDropbox), $"{state}: the preview says {preview.Rows.Single()}");
        /// <summary>The untick is stored and nothing is taken off yet.</summary>
        internal void Waits(string path) => Check.Require(Pair(f, Id).Rules is { Removals: [{ Started: false } removal] } rules && removal.Path == path && !rules.Exclusions.Any(e => e.Path == path),
            $"{state}: {path} does not wait: {string.Join(", ", Pair(f, Id).Rules.Removals)}");
        /// <summary>The removal has ended and the folder stays on the kept side only; besides its rule there are only those of the others, which are not synced.</summary>
        internal async Task LeftOut(string path, params string[] others)
        {
            await Removed();
            TreeCompare.Multiset<(string, Kept)>([(path, PcEmptied ? Kept.Remote : Kept.Local), .. others.Select(o => (o, Kept.Both))],
                Pair(f, Id).Rules.Exclusions.Select(e => (e.Path, e.Kept)), $"{state}: the rules after {path} was left out");
        }
        /// <summary>The records show this size on the emptied or on the kept side.</summary>
        internal Task Seen(bool emptied, string path, long? size) => Until(() => (emptied == PcEmptied ? Row(f, Id, path)?.Local?.Size : Row(f, Id, path)?.Remote?.Size) == size, $"{state}: the change of {path} is seen");

        internal async Task Start(params string[] files) { var (pair, root) = await Synced(f, Name, files); (Id, pc) = (pair.Id, root); await HostWaits.Idle(f.Host, Id); }
        internal Task Save(params string[] paths) => new FolderStatesSave(f.Host).SaveFolders(Pair(f, Id), [.. paths.Select(p => new FolderStateChange(p, state))], false, default);
        internal Task Pause(bool paused) => f.Host.Pause(Pair(f, Id), paused, default);
        internal Task Removed() => Until(() => Pair(f, Id).Rules.Removals.Count == 0 && Idle(f, Id), state + ": the removal ends");
        internal string OnPc(string path) => Path.Combine(pc, path);

        /// <summary>A Save to this state is refused with the one sentence, in the box and at the Save, and changes no rule.</summary>
        internal async Task Refused(string path, string to, string removing)
        {
            var before = Pair(f, Id).Rules;
            foreach (var preview in new[] { true, false })
            {
                string? said = null;
                try { await new FolderStatesSave(f.Host).SaveFolders(Pair(f, Id), [new(path, to)], preview, default); } catch (InvalidDataException e) { said = e.Message; }
                Check.Require(said == Text.Get(TextKey.FolderStillRemoving, (TextArg.Path, removing)), $"{state}: {path} to {to}, preview {preview}: {said ?? "accepted"}");
            }
            var after = Pair(f, Id).Rules;
            Check.Require(after.Exclusions.SequenceEqual(before.Exclusions) && after.Removals.SequenceEqual(before.Removals) && after.FirstSyncs.SequenceEqual(before.FirstSyncs), state + ": a refused Save changed the rules");
        }

        /// <summary>The user writes or, without bytes, deletes a file on the emptied or on the kept side.</summary>
        internal void Change(bool emptied, string path, byte[]? bytes)
        {
            if (emptied == PcEmptied)
            {
                if (bytes == null) { if (Directory.Exists(OnPc(path))) Directory.Delete(OnPc(path), true); else File.Delete(OnPc(path)); return; }
                Directory.CreateDirectory(Path.GetDirectoryName(OnPc(path))!); File.WriteAllBytes(OnPc(path), bytes);
            }
            else if (bytes == null) f.Cloud.User.Delete($"/{Name}/{path}");
            else if (f.Cloud.Snapshot("/" + Name).Entries.Any(e => PathNames.Same(e.Path, $"/{Name}/{path}"))) f.Cloud.User.Edit($"/{Name}/{path}", bytes);
            else f.Cloud.User.Create($"/{Name}/{path}", bytes);
        }

        /// <summary>The user changes files on the emptied side, and the transfer to the kept side does not come through until it is released.</summary>
        internal async Task ChangeUnsent(params string[] paths)
        {
            Hold();
            foreach (var path in paths) Change(true, path, Newer);
            await Until(() => paths.All(p => Row(f, Id, p) is { } row && (PcEmptied ? row.Local?.Size : row.Remote?.Size) == Newer.Length), state + ": the changes are seen");
        }

        /// <summary>The file has these sizes on the emptied and on the kept side; null is absent.</summary>
        internal async Task Require(string path, long? emptied, long? kept)
        {
            var here = Core.LocalFeed.LocalStat.Read(OnPc(path))?.Size; var there = (await f.Cloud.ReadOneAsync($"/{Name}/{path}", default)).Facts?.Size;
            Check.Require((PcEmptied ? (here, there) : (there, here)) == (emptied, kept), $"{state}: {path} has {here?.ToString() ?? "nothing"} on the PC and {there?.ToString() ?? "nothing"} in Dropbox");
        }
        /// <summary>The kept side has exactly these bytes, also where the other version had the same size.</summary>
        internal async Task Holds(string path, byte[] bytes)
        {
            byte[] there;
            if (PcEmptied) { using var copy = new MemoryStream(); await using var stream = f.Cloud.OpenRevision(KeptCopy(path)); await stream.CopyToAsync(copy); there = copy.ToArray(); }
            else there = await File.ReadAllBytesAsync(OnPc(path));
            Check.Require(there.SequenceEqual(bytes), $"{state}: {path} is not the version that was chosen");
        }
        /// <summary>Which copy the kept side holds: a file that went and came back is another one.</summary>
        internal string KeptCopy(string path) => PcEmptied ? f.Cloud.Snapshot("/" + Name).Entries.Single(e => PathNames.Same(e.Path, $"/{Name}/{path}")).Facts!.Rev! : Core.LocalFeed.LocalStat.Read(OnPc(path))!.FileId.ToString();
        /// <summary>The logs of the pair tell of a transfer of this file to the emptied or to the kept side.</summary>
        internal bool Crossed(bool toEmptied, string path) => Crossings(toEmptied, path) != 0;
        /// <summary>How often the logs of the pair tell of it.</summary>
        internal int Crossings(bool toEmptied, string path)
        {
            var op = toEmptied == PcEmptied ? nameof(Op.Download) : nameof(Op.Upload);
            var effect = string.Join(LogLine.FieldSeparator, "", LogLine.EffectKind, op, path, "");
            return Directory.EnumerateFiles(f.LogFolder, "*", SearchOption.AllDirectories).Sum(log =>
            {
                using var text = new StreamReader(File.Open(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                return text.ReadToEnd().Split(effect).Length - 1;
            });
        }
        internal void Reported(params string[] paths) { foreach (var path in paths) Check.Require(Row(f, Id, path)?.LastError == nameof(TextKey.FailRemovalLeftItems), $"{state}: {path} stayed without a notice"); }
    }

    /// <summary>A change on the emptied side that has not reached the kept side goes there first, for one file and for a folder; then the copies go.</summary>
    internal static Task UnsentGoesFirst() => BothWays(async c =>
    {
        await c.Start("one.txt", "F/edit.txt", "F/same.txt");
        await c.ChangeUnsent("one.txt", "F/edit.txt", "F/new.txt");
        await c.Save("one.txt", "F");
        var repeated = (await new FolderStatesSave(c.F.Host).SaveFolders(Pair(c.F, c.Id), [new("F", c.State)], true, default)).Rows.Single();
        Check.Require(repeated.Stored == c.State && repeated.ToPc + repeated.ToDropbox == 2 && FolderChangeText.Nested(repeated) == "",
            $"{c.State}: choosing the waiting removal again: {repeated}");
        Check.Require(Pair(c.F, c.Id).Rules is { Exclusions.Count: 0 } rules && rules.Removals.All(r => !r.Started) && rules.Removals.Count == 2, c.State + ": a copy goes before its change is sent");
        c.Release();
        await c.Removed();
        await c.Require("one.txt", null, 4); await c.Require("F/edit.txt", null, 4); await c.Require("F/new.txt", null, 4); await c.Require("F/same.txt", null, 3);
        foreach (var path in new[] { "one.txt", "F" }) Check.Require(Row(c.F, c.Id, path)?.LastError == null, $"{c.State}: {path} is reported: {Row(c.F, c.Id, path)?.LastError}");
    });

    /// <summary>Before sync stops the user reads what still waits: in the box of each way to stop it, and on the command line. Without a change nothing is said.</summary>
    internal static Task ToldBeforeSyncStops() => BothWays(async c =>
    {
        await c.Start("F/edit.txt", "F/same.txt", "G/same.txt");
        await c.ChangeUnsent("F/edit.txt", "F/new.txt", "new.txt");
        string Waiting(string path, int count) => Text.Get(TextKey.StatusPendingIncoming, (TextArg.Path, path), (TextArg.Count, c.PcEmptied ? "0" : count.ToString()), (TextArg.Total, c.PcEmptied ? count.ToString() : "0"));
        foreach (var state in new[] { FolderStateChange.NotSynced, FolderStateChange.PcOnly, FolderStateChange.DropboxOnly })
        {
            var shown = (await new FolderStatesSave(c.F.Host).SaveFolders(Pair(c.F, c.Id), [new("F", state), new("new.txt", state), new("G", state)], true, default)).Rows.Select(FolderChangeText.Nested).ToArray();
            var after = Text.Get(TextKey.FolderSyncsFirst) + Environment.NewLine + Text.Get(TextKey.FolderLeaveUnchanged);
            string[] told = state == FolderStateChange.NotSynced ? [Waiting("F", 2), Waiting("new.txt", 1), ""] : [after, after, after];
            Check.Require(shown.SequenceEqual(told), $"{c.State}, to {state}: the box says {string.Join(" | ", shown)}");
        }
        int? rulesWhenTold = null;
        using var output = new Told(line => { if (line == Waiting("F", 2)) rulesWhenTold = Pair(c.F, c.Id).Rules.Exclusions.Count; }); using var error = new StringWriter();
        var exit = await FixtureCommand.Run(["pairs", "exclude", "--pair", c.Id, "--rel", "F"], new HostApi(c.F.Host, c.F.Commands), output, error, default);
        Check.Require(exit == 0 && rulesWhenTold == 0 && Pair(c.F, c.Id).Rules.Exclusions.Count == 1, $"{c.State}: exit {exit}, rules when told {rulesWhenTold}: {error}");
        foreach (var (path, keep) in new[] { ("new.txt", FolderStateChange.PcOnly), ("G", FolderStateChange.DropboxOnly) })
        {
            string[] sentences = [Text.Get(TextKey.FolderSyncsFirst), Text.Get(TextKey.FolderLeaveUnchanged)];
            var said = new List<(string Line, bool Stored)>();
            using var lines = new Told(line => { if (sentences.Contains(line)) said.Add((line, Pair(c.F, c.Id).Rules.Removals.Any(r => r.Path == path))); });
            exit = await FixtureCommand.Run(["pairs", "exclude", "--pair", c.Id, "--rel", path, "--keep", keep], new HostApi(c.F.Host, c.F.Commands), lines, error, default);
            Check.Require(exit == 0 && said.SequenceEqual(sentences.Select(line => (line, false))), $"{c.State}, {path} to {keep}: exit {exit}, told {string.Join(" | ", said)}: {error}");
        }
        c.Release();
    });
    private sealed class Told(Action<string> line) : StringWriter
    {
        public override Task WriteLineAsync(string? value) { line(value ?? ""); return base.WriteLineAsync(value); }
    }

    /// <summary>A second Save inside a folder whose removal has not started is refused; the first one then runs as confirmed. The folder itself can be ticked again.</summary>
    internal static Task SecondSaveInside() => BothWays(async c =>
    {
        await c.Start("A/B/in.txt", "A/out.txt");
        await c.Pause(true);
        await c.Save("A");
        await c.Refused("A/B", FolderStateChange.Synced, "A"); await c.Refused("A/B", FolderStateChange.NotSynced, "A");
        await ExclusionLoopChecks.Save(c.F, c.Id, "A", FolderStateChange.Synced);
        Check.Require(Pair(c.F, c.Id).Rules is { Exclusions.Count: 0, Removals.Count: 0, FirstSyncs.Count: 0 }, c.State + ": ticking the folder again left something of the untick");
        await c.Pause(false); await HostWaits.Idle(c.F.Host, c.Id); await c.Require("A/B/in.txt", 3, 3); await c.Pause(true);
        await c.Save("A");
        c.Waits("A");
        await c.Pause(false);
        await c.Removed();
        await c.Require("A/B/in.txt", null, 3); await c.Require("A/out.txt", null, 3);
        await ExclusionLoopChecks.Save(c.F, c.Id, "A/B", FolderStateChange.Synced);
        await Until(() => Pair(c.F, c.Id).Rules.FirstSyncs.Count == 0 && Idle(c.F, c.Id), "the tick after the removal");
        await c.Require("A/B/in.txt", 3, 3); await c.Require("A/out.txt", null, 3);
    });

    /// <summary>A folder is set back while half of it is taken off: that waits for the end, and then every file comes back and none goes on the kept side.</summary>
    internal static Task SetBackHalfWay() => BothWays(async c =>
    {
        string[] files = ["F/a.txt", "F/b.txt", "F/c.txt"];
        await c.Start(files);
        var before = files.Select(c.KeptCopy).ToArray();
        c.Reader.ProbeFails = true; // Dropbox cannot be asked when the removal starts: it starts all the same, item by item.
        await c.Pause(true);
        await c.Save("F");
        // Items go in descending order and Dropbox is asked about each one: the last one waits there while the others are gone.
        var last = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        c.Reader.ReadGate = ($"/{Case.Name}/F/a.txt", last);
        await c.Pause(false);
        await c.Reader.ReadEntered.Task.WaitAsync(Check.HangLimit);
        await c.Require("F/a.txt", 3, 3); await c.Require("F/b.txt", null, 3); await c.Require("F/c.txt", null, 3);
        await c.Refused("F", FolderStateChange.Synced, "F");
        last.SetResult();
        await c.Removed();
        await ExclusionLoopChecks.Save(c.F, c.Id, "F", FolderStateChange.Synced);
        await Until(() => Pair(c.F, c.Id).Rules.FirstSyncs.Count == 0 && Idle(c.F, c.Id), c.State + ": the copy back");
        foreach (var file in files) await c.Require(file, 3, 3);
        Check.Require(files.Select(c.KeptCopy).SequenceEqual(before), $"{c.State}: a kept file was replaced: {string.Join(", ", files.Select(c.KeptCopy))}, not {string.Join(", ", before)}");
    });

    /// <summary>A folder is ticked again as soon as its copy is gone, before Dropbox tells of it, with choices that would delete the kept copy. It is only
    /// copied back, also when the pair is paused meanwhile.</summary>
    internal static Task TickedAgainAtOnce() => BothWays(async c =>
    {
        string[] files = ["F/a.txt", "F/In/b.txt"];
        await c.Start(files);
        var before = files.Select(c.KeptCopy).ToArray();
        foreach (var paused in new[] { false, true })
        {
            await HostWaits.Idle(c.F.Host, c.Id);
            var hold = c.Reader.FeedHold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await c.Save("F");
            await Until(() => Pair(c.F, c.Id).Rules.Removals.Count == 0, c.State + ": the removal ends");
            if (paused) await c.Pause(true);
            var saved = (await ExclusionLoopChecks.Save(c.F, c.Id, "F", FolderStateChange.Synced, c.PcEmptied ? OptionKeys.PcValue : OptionKeys.DropboxValue, FolderStateChange.Match)).Rows.Single();
            Check.Require(!saved.Appeared && saved.Outcome == (c.PcEmptied ? FolderStateOutcome.CopyToPc : FolderStateOutcome.CopyToDropbox), $"{c.State}, paused {paused}: ticked again: {saved.Outcome}, appeared {saved.Appeared}");
            c.Reader.FeedHold = null; hold.SetResult();
            if (paused) await c.Pause(false);
            await Until(() => Pair(c.F, c.Id).Rules.FirstSyncs.Count == 0 && Idle(c.F, c.Id), $"{c.State}, paused {paused}: the copy back");
            foreach (var file in files) await c.Require(file, 3, 3);
            Check.Require(files.Select(c.KeptCopy).SequenceEqual(before), $"{c.State}, paused {paused}: a kept file was replaced: {string.Join(", ", files.Select(c.KeptCopy))}, not {string.Join(", ", before)}");
        }
    });

    /// <summary>The folder was read before its copy went, and that outdated reading is stored after the end of the removal, so the folder counts as there
    /// again. Ticked then, with any choices, it is copied back and the kept copy stays; a file that is really new on the emptied side syncs too.</summary>
    internal static Task TickedAgainFromAnOutdatedReading() => BothWays(async c =>
    {
        string[] files = ["F/a.txt", "F/In/b.txt"];
        await c.Start(files);
        var before = files.Select(c.KeptCopy).ToArray();
        var added = 0;
        foreach (var (differs, oneSide) in FolderStatePlanChecks.Choices)
            foreach (var arrives in new[] { false, true })
            {
                var what = $"{c.State}, {differs} and {oneSide}, a new file {arrives}";
                await HostWaits.Idle(c.F.Host, c.Id);
                var outdated = Row(c.F, c.Id, "F")!;
                await c.Save("F");
                await c.Removed();
                await c.Pause(true);
                var observed = c.F.Host.Store!.Observed;
                if (c.PcEmptied) await observed.ApplyLocalAsync(c.Id, [new("F", outdated.Local)], null, default);
                else await observed.ApplyRemoteAsync(c.Id, [new("F", outdated.Remote)], null, default);
                var arrival = $"F/new{added}.txt";
                if (arrives) { c.Change(true, arrival, Newer); added++; }
                var saved = (await ExclusionLoopChecks.Save(c.F, c.Id, "F", FolderStateChange.Synced, differs, oneSide)).Rows.Single();
                Check.Require(saved.Appeared && saved.Outcome == (c.PcEmptied ? FolderStateOutcome.CopyToPc : FolderStateOutcome.CopyToDropbox), $"{what}: {saved.Outcome}, appeared {saved.Appeared}");
                await c.Pause(false);
                await Until(() => Pair(c.F, c.Id).Rules.FirstSyncs.Count == 0 && Idle(c.F, c.Id), what + ": the copy back");
                foreach (var file in files) await c.Require(file, 3, 3);
                for (int i = 0; i < added; i++) await c.Require($"F/new{i}.txt", Newer.Length, Newer.Length);
                Check.Require(files.Select(c.KeptCopy).SequenceEqual(before), $"{what}: a kept file was replaced: {string.Join(", ", files.Select(c.KeptCopy))}, not {string.Join(", ", before)}");
            }
    });

    /// <summary>While the pair is paused, the emptied side gets a new file and a newer version of another one, and nothing has read them when the folder, or
    /// only one in it, is ticked again. The new file and the newest version end on both sides, nothing goes, and what was not ticked stays out.</summary>
    internal static Task TickedAgainAfterChangesWhilePaused() => BothWays(async c =>
    {
        string[] folders = ["F", "G"], files = ["F/a.txt", "F/In/b.txt", "G/a.txt", "G/In/b.txt"];
        await c.Start(files);
        // Dropbox gives this version an old time, which the PC's copy takes over.
        foreach (var folder in folders) c.F.Cloud.User.Create($"/{Case.Name}/{folder}/In/differs.txt", Bytes, DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds());
        await Until(() => folders.All(folder => Row(c.F, c.Id, folder + "/In/differs.txt") is { Local: not null, Base: not null }) && Idle(c.F, c.Id), c.State + ": the older version is on both sides");
        var before = files.Select(c.KeptCopy).ToArray();
        await c.Save(folders);
        await c.Removed();
        await c.Pause(true);
        foreach (var folder in folders) { await c.Require(folder + "/In/differs.txt", null, 3); c.Change(true, folder + "/In/new.txt", Newer); c.Change(true, folder + "/In/differs.txt", Newer); }
        foreach (var path in new[] { "F", "G/In" })
        {
            var saved = (await ExclusionLoopChecks.Save(c.F, c.Id, path, FolderStateChange.Synced)).Rows.Single();
            Check.Require(!saved.Appeared, $"{c.State}: the files made while the pair was paused were read before {path} was ticked");
        }
        await c.Pause(false);
        await Until(() => Pair(c.F, c.Id).Rules.FirstSyncs.Count == 0 && Idle(c.F, c.Id), c.State + ": the folders sync again");
        foreach (var folder in folders)
        {
            await c.Require(folder + "/In/new.txt", 4, 4); await c.Require(folder + "/In/differs.txt", 4, 4); await c.Require(folder + "/In/b.txt", 3, 3);
        }
        await c.Require("F/a.txt", 3, 3); await c.Require("G/a.txt", null, 3);
        Check.Require(files.Select(c.KeptCopy).SequenceEqual(before), $"{c.State}: a kept file was replaced: {string.Join(", ", files.Select(c.KeptCopy))}, not {string.Join(", ", before)}");
    });

    /// <summary>The delete of an emptied folder gets no answer and the folder is still there: the removal has not ended, so the folder cannot be set back.</summary>
    internal static async Task UnansweredDelete()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var (pair, pc) = await Synced(f, "Unanswered", "F/a.txt");
        await HostWaits.Idle(f.Host, pair.Id);
        for (int i = 1; i <= 2; i++) f.Cloud.Faults.Add(new(nameof(IRemoteWriter.DeleteAsync), 0, i, FaultKind.LostBeforeWrite));
        await ExclusionLoopChecks.Save(f, pair.Id, "F", FolderStateChange.PcOnly);
        await Until(() => f.Cloud.Faults.PendingCount < 2, "the first delete without an answer");
        string? said = null;
        try { await ExclusionLoopChecks.Save(f, pair.Id, "F", FolderStateChange.Synced); } catch (InvalidDataException e) { said = e.Message; }
        Check.Require(said == Text.Get(TextKey.FolderStillRemoving, (TextArg.Path, "F")), "A folder whose delete has no answer yet was set back: " + (said ?? "accepted"));
        await Until(() => Pair(f, pair.Id).Rules.Removals.Count == 0 && Idle(f, pair.Id), "the removal ends");
        Check.Require(!await InDropbox(f, "/Unanswered/F") && File.Exists(Path.Combine(pc, "F/a.txt")) && Row(f, pair.Id, "F")?.LastError == null, "The confirmed removal did not finish on its side only");
    }

    /// <summary>Dropbox answers "busy" to the deletes of a confirmed removal, for the whole folder and item by item: it is finished later and nothing is reported.</summary>
    internal static async Task BusyDeletes()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var (pair, pc) = await Synced(f, "Busy", "F/a.txt", "F/b.txt", "F/c.txt");
        await HostWaits.Idle(f.Host, pair.Id);
        foreach (var i in new[] { 1, 3 }) f.Cloud.Faults.Add(new(nameof(IRemoteWriter.DeleteAsync), 0, i, FaultKind.NamespaceBusy));
        await ExclusionLoopChecks.Save(f, pair.Id, "F", FolderStateChange.PcOnly);
        await Until(() => Pair(f, pair.Id).Rules.Removals.Count == 0 && Idle(f, pair.Id), "the removal ends");
        Check.Require(f.Cloud.Faults.PendingCount == 0, "Dropbox was not busy often enough");
        Check.Require(!await InDropbox(f, "/Busy/F") && Row(f, pair.Id, "F")?.LastError == null, $"A busy answer ended the removal: notice {Row(f, pair.Id, "F")?.LastError}");
        foreach (var file in new[] { "F/a.txt", "F/b.txt", "F/c.txt" }) Check.Require(File.Exists(Path.Combine(pc, file)), file + " went on the kept side");
    }

    /// <summary>One file is open in a program while its folder is taken off the PC. It stays on both sides and is reported; everything else goes at once, a second
    /// folder too, and other files sync on.</summary>
    internal static async Task OneFileInUse()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var (pair, pc) = await Synced(f, "InUse", "F/S/open.txt", "F/S/same.txt", "F/same.txt", "G/same.txt");
        await HostWaits.Idle(f.Host, pair.Id);
        using (var held = new FileStream(Path.Combine(pc, "F/S/open.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await new FolderStatesSave(f.Host).SaveFolders(Pair(f, pair.Id), [new("F", FolderStateChange.DropboxOnly), new("G", FolderStateChange.DropboxOnly)], false, default);
            File.WriteAllBytes(Path.Combine(pc, "other.txt"), Bytes);
            await Until(async () => Pair(f, pair.Id).Rules.Removals.Count == 0 && Idle(f, pair.Id) && await InDropbox(f, "/InUse/other.txt"), "the removals end");
            // A session that failed waits before the next one, and its log says so.
            using var log = new StreamReader(File.Open(f.Host.CurrentLog(pair.Id)!.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            Check.Require(!log.ReadToEnd().Contains($"Wait{LogLine.FieldSeparator}{nameof(PairLoop)}"), "One open file made the whole pair start again");
            var here = Directory.EnumerateFiles(pc, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(pc, p).Replace('\\', '/')).Order().ToArray();
            Check.Require(here.SequenceEqual(["F/S/open.txt", "other.txt"]), "Left on the PC: " + string.Join(", ", here));
        }
        foreach (var file in new[] { "F/S/open.txt", "F/S/same.txt", "F/same.txt", "G/same.txt" }) Check.Require(await InDropbox(f, "/InUse/" + file), file + " went on the kept side");
        Check.Require(Row(f, pair.Id, "F")?.LastError == nameof(TextKey.FailRemovalLeftItems) && Row(f, pair.Id, "G")?.LastError == null, "The open file is not reported, or the second folder is");
    }

    /// <summary>The bin takes the unticked folder apart, and while it copies the first file the user edits the other one: that edit stays and is reported.</summary>
    internal static async Task EditedWhileTakenApart()
    {
        string pc = "", taken = "", edited = "";
        await using var f = new HostContractChecks.Fixture(wrapLocal: files => new TestDoubles.BinInOtherStorage(files, path =>
        {
            if (taken != "") return;
            (taken, edited) = (path, path == "F/a.txt" ? "F/b.txt" : "F/a.txt");
            File.WriteAllBytes(Path.Combine(pc, edited), Newer);
        }));
        await f.Start();
        (var pair, pc) = await Synced(f, "Apart", "F/a.txt", "F/b.txt");
        await HostWaits.Idle(f.Host, pair.Id);
        await ExclusionLoopChecks.Save(f, pair.Id, "F", FolderStateChange.DropboxOnly);
        await Until(() => Pair(f, pair.Id).Rules.Removals.Count == 0 && Idle(f, pair.Id), "the removal ends");
        Check.Require(taken != "" && !File.Exists(Path.Combine(pc, taken)) && File.Exists(Path.Combine(pc, edited)) && File.ReadAllBytes(Path.Combine(pc, edited)).SequenceEqual(Newer),
            $"The edit of {edited} went into the bin unsent, or {taken} stayed");
        Check.Require(await InDropbox(f, "/Apart/F/a.txt") && await InDropbox(f, "/Apart/F/b.txt") && Row(f, pair.Id, "F")?.LastError == nameof(TextKey.FailRemovalLeftItems), "The kept side lost a file, or the edited one is not reported");
    }

    /// <summary>A new pair on a folder that Dropbox's own app synced: what that app ignores is not sent, until the user ticks it. A mark that was cleared counts for nothing.</summary>
    internal static async Task IgnoredByDropbox()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var pc = f.Folder.CreateSubdirectory("Marked").FullName;
        foreach (var file in new[] { "plain.txt", "marked.txt", "cleared.txt", "Build/Deep/out.txt", "Work/in.txt", "Work/Cache/c.txt" }) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(pc, file))!); File.WriteAllBytes(Path.Combine(pc, file), Bytes); }
        foreach (var (item, value) in new[] { ("marked.txt", "1"), ("cleared.txt", ""), ("Build", "1"), ("Build/Deep", "1"), ("Work/Cache", "1") }) File.WriteAllText(Path.Combine(pc, item) + ":com.dropbox.ignored", value);
        var pair = await f.Add("Marked");
        await Until(() => Pair(f, pair.Id).FirstSyncDone && Idle(f, pair.Id), "the first sync");
        void Sent(params string[] files)
        {
            var there = f.Cloud.Snapshot("/Marked").Entries.Where(e => e.Facts is { IsFolder: false }).Select(e => e.Path["/Marked/".Length..]).Order(StringComparer.Ordinal).ToArray();
            Check.Require(there.SequenceEqual(files), "In Dropbox: " + string.Join(", ", there));
        }
        Sent("Work/in.txt", "cleared.txt", "plain.txt");
        Check.Require(Pair(f, pair.Id).Rules.Exclusions.All(e => e.Kept == Kept.Both) && File.Exists(Path.Combine(pc, "Build/Deep/out.txt")) && File.Exists(Path.Combine(pc, "marked.txt")), "An ignored item was touched on the PC");
        await ExclusionLoopChecks.Save(f, pair.Id, "Build", FolderStateChange.Synced, null, FolderStateChange.Keep);
        await Until(() => Pair(f, pair.Id).Rules.FirstSyncs.Count == 0 && Idle(f, pair.Id), "the tick");
        Sent("Build/Deep/out.txt", "Work/in.txt", "cleared.txt", "plain.txt");
    }

    /// <summary>What the kept side loses or changes after the removal started stays on the emptied side; the rest goes.</summary>
    internal static Task KeptCopyGone() => BothWays(async c =>
    {
        await c.Start("one.txt", "F/gone.txt", "F/newer.txt", "F/same.txt");
        await c.Pause(true);
        var store = c.F.Host.Store!.Pairs;
        foreach (var path in new[] { "one.txt", "F" }) // Started in a session that ended before it took anything.
            await store.SetRulesAsync(c.Id, r => r.KeepOneSide(path, c.PcEmptied ? Kept.Remote : Kept.Local, Row(c.F, c.Id, path)).Rules, default);
        c.Change(false, "one.txt", null); c.Change(false, "F/gone.txt", null); c.Change(false, "F/newer.txt", Newer);
        await c.Pause(false);
        await c.Removed();
        await c.Require("one.txt", 3, null); await c.Require("F/gone.txt", 3, null); await c.Require("F/newer.txt", 3, 4); await c.Require("F/same.txt", null, 3);
        c.Reported("one.txt", "F");
    });

    /// <summary>A folder is unticked over one that was Not synced: nothing was observed in the inner one, so its records prove nothing.</summary>
    internal static Task InnerRuleReplaced() => BothWays(async c =>
    {
        await c.Start("A/same.txt", "A/B/gone.txt", "A/B/same.txt");
        await ExclusionLoopChecks.Save(c.F, c.Id, "A/B", FolderStateChange.NotSynced);
        Check.Require(Row(c.F, c.Id, "A/B/gone.txt")?.Base != null, "The Not synced Save did not keep its records: the caught-up check failed");
        c.Change(false, "A/B/gone.txt", null);
        await HostWaits.Idle(c.F.Host, c.Id);
        await c.Save("A");
        await c.Removed();
        await c.Require("A/B/gone.txt", 3, null); await c.Require("A/B/same.txt", null, 3); await c.Require("A/same.txt", null, 3);
        c.Reported("A");
    });
}
