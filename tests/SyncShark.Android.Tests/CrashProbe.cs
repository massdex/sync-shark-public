using Android.App;
using Android.Database;
using Android.OS;
using Android.Runtime;
using SyncShark.Core.Store;
using Uri = global::Android.Net.Uri;
using Process = global::Android.OS.Process;

namespace SyncShark.Android.Tests;

/// <summary>Hosts crash fixtures, and the app that only imitates a file, in a private process so the instrumentation survives their death.</summary>
[ContentProvider(new[] { CrashProbe.Authority }, Exported = false, Process = ":crash")]
public sealed class CrashProbe : ContentProvider
{
    public CrashProbe() { }
    public CrashProbe(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

    private const string Authority = "io.massdex.syncshark.tests.crash";
    internal const string ByHand = "in a download by hand";
    public override bool OnCreate() => true;
    public override string? GetType(Uri uri) => null;
    public override ICursor? Query(Uri uri, string[]? p, string? s, string[]? args, string? order) => throw new NotSupportedException();
    public override Uri? Insert(Uri uri, ContentValues? values) => throw new NotSupportedException();
    public override int Delete(Uri uri, string? s, string[]? args) => throw new NotSupportedException();
    public override int Update(Uri uri, ContentValues? values, string? s, string[]? args) => throw new NotSupportedException();
    internal static async Task Restart(Context context, string boundary)
    {
        string key = Guid.NewGuid().ToString("N");
        using var disk = new TestStorage(context, key);
        using var uri = Uri.Parse("content://" + Authority)!;
        var resolver = context.ContentResolver!;
        using var data = new Bundle(); data.PutString("key", key);
        using var client = resolver.AcquireUnstableContentProviderClient(uri)!;
        var reached = await Asked(client, "arm", boundary, data) ?? throw new IOException("Crash boundary not reached");
        var pid = reached.GetInt("pid");
        await Kill(client, pid, boundary);
        using var restarted = resolver.AcquireUnstableContentProviderClient(uri)!;
        var result = await Asked(restarted, "recover", boundary, data);
        Check.Require(result != null && result.GetInt("pid") != pid, "Expected a fresh engine process");
    }
    private static async Task Kill(ContentProviderClient client, int pid, string boundary)
    {
        Check.Require(pid > 0 && pid != Process.MyPid(), "Refusing to kill the instrumentation process");
        Process.KillProcess(pid);
        await StageLimit.Run("the killed process is gone", async token =>
        {
            try { while (true) { token.ThrowIfCancellationRequested(); await Asked(client, "ping", boundary, null); } }
            catch (DeadObjectException) { }
        });
    }
    /// <summary>Gives <paramref name="use"/> a way to open a file that an app in the other process imitates. A collection of the runtime stops all its
    /// threads and waits for one that stands in a read, so no limit here could end a read without an answer: the other process ends itself at the limit,
    /// and the read with it. The case ends it on every way out once it knows its number. A process that never answered the first question has no known
    /// number and no limit: it is left as it is. The failures from that question on are told together.</summary>
    internal static async Task Imitate(Context context, byte[] bytes, Func<Func<ParcelFileDescriptor>, Task> use)
    {
        const string file = "file that the other process imitates";
        var uri = Uri.Parse("content://" + Authority + "/" + Convert.ToHexString(bytes))!; // Not disposed here: a call that outlasts its limit still uses it.
        var coming = Task.Run(() => context.ContentResolver!.AcquireUnstableContentProviderClient(uri));
        ContentProviderClient client;
        try { client = await StageLimit.Run(file + ": start of the process", token => coming.WaitAsync(token)) ?? throw new IOException("The other process did not start"); }
        catch { _ = CloseLate(); throw; }
        async Task CloseLate()
        {
            try { (await coming)?.Close(); }
            catch (Exception e) { global::Android.Util.Log.Error("SyncTests", "The client of the other process that came late: " + e); }
        }
        var failures = new List<Exception>();
        async Task Note(Func<Task> step) { try { await step(); } catch (Exception e) { failures.Add(e); } }
        var pid = 0;
        var reading = Task.CompletedTask;
        await Note(async () =>
        {
            pid = (await Asked(client, "ping", file, null))!.GetInt("pid"); // Asked before the limit is set, so that the process can be ended even if that call hangs.
            await Asked(client, "limit", file, null);
            reading = Task.Run(() => use(() => client.OpenFile(uri, "r")!)); // An open or a read holds its thread.
            await StageLimit.Run(file + ": open and read", token => Task.WhenAny(reading).WaitAsync(token));
        });
        if (pid != 0) await Note(() => Kill(client, pid, file));
        await Note(() => StageLimit.Run(file + ": end of the read after the end of the process", token => reading.WaitAsync(token)));
        await Note(() => { client.Close(); return Task.CompletedTask; });
        if (failures.Count > 0) throw new AggregateException(failures);
    }
    // A call into the other process takes no cancel: at the limit only the wait for its answer ends.
    private static Task<Bundle?> Asked(ContentProviderClient client, string method, string boundary, Bundle? data) =>
        StageLimit.Run($"other process, {boundary}: {method}", token => Task.Run(() => client.Call(method, boundary, data)).WaitAsync(token));
    /// <summary>The file that this process imitates; its bytes are in the address. Unlike the answer to a call, this one closes the descriptor here
    /// once it is handed over, so that only the reader holds the file.</summary>
    public override ParcelFileDescriptor? OpenFile(Uri uri, string mode) => SelectedDocuments.Imitated(Convert.FromHexString(uri.LastPathSegment!));
    private static async Task EndAtLimit()
    {
        await Task.Delay(Check.HangLimit);
        global::Android.Util.Log.Error("SyncTests", $"The process that imitates a file was not ended within {Check.HangLimit}: it ends itself");
        Process.KillProcess(Process.MyPid());
    }
    public override Bundle Call(string method, string? boundary, Bundle? extras)
    {
        if (method == "limit") _ = EndAtLimit();
        else if (method != "ping")
        {
            var key = Guid.ParseExact(extras!.GetString("key")!, "N").ToString("N");
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var run = Task.Run(() => Exercise(new TestHost(Context!, key), boundary!, method == "recover", reached));
            // Binder.Call is synchronous. An early error must win over a missing boundary signal.
            Task.WhenAny(reached.Task, run).WaitAsync(Check.HangLimit).GetAwaiter().GetResult().GetAwaiter().GetResult();
        }
        var reply = new Bundle(); reply.PutInt("pid", Process.MyPid()); return reply;
    }
    private static async Task Exercise(TestHost world, string boundary, bool recover, TaskCompletionSource reached)
    {
        void Freeze() { reached.SetResult(); using var hold = new ManualResetEventSlim(); hold.Wait(); }
        if (boundary == ByHand)
        {
            await DownloadByHand(world, recover, Freeze);
            return;
        }
        const string id = "pair", name = "item", remote = "/Parent/item";
        byte[] old = [4], incoming = boundary == "download-visible" ? new byte[SettingsParser.Load().StreamCopyBufferBytes + 1] : [6, 7];
        if (boundary == "download-visible") boundary = "download";
        var path = Path.Combine(world.Parent, name);
        bool synced = boundary is "download" or "recycle";
        var initial = synced ? old : incoming;
        var stamp = DateTimeOffset.FromUnixTimeSeconds(1);
        string[] walkLeaves = boundary == "walk" ? ["offline-a", "offline-b"] : [];
        await world.Open(boundary == "walk" && !recover ? observer => new InterruptedWalk(observer, (_, _) => { Freeze(); return Task.CompletedTask; }) : null);
        if (!recover) await world.Add(id);
        else (world.Accounts[id] = new FakeDropbox(TimeProvider.System)).User.CreateFolder("/Parent");
        var cloud = world.Accounts[id];
        var prior = cloud.User.Create(remote, initial, stamp.ToUnixTimeSeconds());
        if (synced && !recover) { await world.Start(); await world.Settle(); await world.Stop(); await world.Open(); }
        if (synced && !(recover && boundary == "download")) Check.Require(world.Definition(id).FirstSyncDone && world.Store.Pairs.Find(id, PathNames.Key(name))?.Base?.RemoteRev == prior.Rev, "No synced base before remote edit");
        var version = synced ? cloud.User.Edit(remote, incoming, prior.Modified + 1) : prior;
        if (recover)
        {
            await VerifyRestart(world, boundary, id, name, old, incoming, prior, version, walkLeaves);
            await world.Stop(); return;
        }
        var pair = world.Definition(id);
        if (!synced) { File.WriteAllBytes(path, initial); File.SetLastWriteTimeUtc(path, stamp.UtcDateTime); }
        foreach (var leaf in walkLeaves) File.WriteAllText(Path.Combine(world.Parent, leaf), leaf);
        switch (boundary)
        {
            case "walk": case "download":
                if (boundary == "download") world.Accounts[id].DuringDownload = Freeze;
                await world.Start(); await world.Settle(); break;
            case "recycle":
                await world.Disk.Files.Recycle(pair, name, world.Disk.Files.Read(pair, name)!, default); Freeze(); break;
            case "record":
                var local = world.Disk.Files.Read(pair, name)!;
                Check.Require(local.MtimeTicks == stamp.UtcTicks, "Record fixture timestamp mismatch");
                await world.Store.Observed.ApplyLocalAsync(id, [new(name, local)], null, default);
                var row = world.Store.Pairs.Find(id, PathNames.Key(name))!;
                await world.Store.Base.RecordAsync(id, new RecordBoundary(new(row, RecordKind.Synced, local, version, null, null, 0), Freeze), default); break;
            default: throw new ArgumentException(boundary);
        }
        throw new InvalidDataException("Crash boundary never reached: " + boundary);
    }

    // The process is killed while the download is being filled. Notices a note that is missing then, that is not whole or that goes with the process, a
    // start of the host that leaves the piece, and one that deletes a piece without a note. It does not show which of the two files was made first.
    private static async Task DownloadByHand(TestHost world, bool recover, Action freeze)
    {
        await world.Open();
        var target = Directory.CreateDirectory(Path.Combine(world.Disk.Root, "Picked")).FullName;
        if (!recover)
            await ((ISelectedFiles)world.Disk.Files).Export(target, "Report.txt", _ =>
            {
                var name = Path.GetFileName(Directory.GetFiles(target).Single());
                Check.Require(StageNames.IsExport(name) && File.Exists(Path.Combine(world.DownloadNotes, name)), "The running download has no piece or no note");
                freeze();
                return Task.CompletedTask;
            }, default);
        var piece = Directory.GetFiles(target).Single();
        var note = Directory.GetFiles(world.DownloadNotes).Single();
        var place = File.ReadAllText(note);
        Check.Require(StageNames.IsExport(Path.GetFileName(piece)) && Path.GetFileName(note) == Path.GetFileName(piece) && Path.GetFileName(place) == Path.GetFileName(piece)
            && File.Exists(place), "The kill did not leave one piece and its whole note");
        var withoutNote = StageNames.ForExport(target);
        File.WriteAllText(withoutNote, "piece");
        await world.Start();
        Check.Require(!File.Exists(piece) && !File.Exists(note) && File.Exists(withoutNote), "The start left the piece or its note, or deleted a piece without a note");
        await world.Stop();
    }

    private static async Task VerifyRestart(TestHost world, string boundary, string id, string name, byte[] old, byte[] incoming, RemoteFacts prior, RemoteFacts version, string[] walkLeaves)
    {
        var path = Path.Combine(world.Parent, name);
        var cloud = world.Accounts[id];
        if (boundary == "download")
        {
            await VerifyDownloadRestart(world, id, name, old, incoming, prior, version);
            return;
        }
        var stages = Directory.GetFiles(world.Parent).Where(p => StageNames.IsStage(Path.GetFileName(p))).ToArray();
        if (boundary == "record") Check.Require(world.Store.Pairs.Find(id, PathNames.Key(name))?.Base == null, "Half-record survived process death");
        if (boundary == "recycle") Check.Require(!Directory.Exists(path) && !File.Exists(path) && Directory.EnumerateFiles(world.Disk.State, name, SearchOption.AllDirectories).Any(p => File.ReadAllBytes(p).SequenceEqual(old)), "Old bytes not secured before placement");
        await world.Start(); await world.Settle();
        Check.Require(File.ReadAllBytes(path).SequenceEqual(incoming) && stages.All(File.Exists) && world.Store.Pairs.Find(id, PathNames.Key(name))?.Base?.RemoteRev == version.Rev, "Restart did not recover the remote version");
        foreach (var leaf in walkLeaves) Check.Require((await cloud.ReadOneAsync("/Parent/" + leaf, default)).Facts != null, "Restart missed " + leaf);
    }

    private static async Task VerifyDownloadRestart(TestHost world, string id, string name, byte[] old, byte[] incoming, RemoteFacts prior, RemoteFacts version)
    {
        var path = Path.Combine(world.Parent, name);
        var initial = BytesAt(path);
        var stages = Directory.GetFiles(world.Parent).Where(p => StageNames.IsStage(Path.GetFileName(p), id))
            .ToDictionary(p => p, File.ReadAllBytes);
        var cloud = world.Accounts[id];
        bool firstSyncDone = world.Definition(id).FirstSyncDone;
        var beforeRow = world.Store.Pairs.Find(id, PathNames.Key(name));
        var beforeCursor = await world.Store.Observed.RemoteCursorAsync(id, default);
        Exception? recovery = null;
        try { await world.Start(); await world.Settle(); } catch (Exception e) { recovery = e; }
        var target = BytesAt(path);
        var pair = world.Definition(id);
        var current = (await cloud.ReadOneAsync(PathNames.RootedDropboxPath(pair.RemoteRoot, name), default)).Facts;
        var row = world.Store.Pairs.Find(id, PathNames.Key(name));
        var bin = Path.Combine(world.Disk.State, ResourceNames.RootBinFolder);
        var saved = Directory.Exists(bin) ? Directory.GetFiles(bin, "*", SearchOption.AllDirectories) : Array.Empty<string>();
        bool InBin(string leaf, byte[] bytes) => saved.Any(f => Path.GetFileName(f) == leaf && File.ReadAllBytes(f).SequenceEqual(bytes));
        var checks = new Dictionary<string, bool> { ["pre.first.sync"] = firstSyncDone, ["pre.base.rev"] = beforeRow?.Base?.RemoteRev == prior.Rev, ["pre.stage.count"] = stages.Count == 1, ["pre.target.old"] = initial?.SequenceEqual(old) == true,
            ["post.settled"] = recovery == null, ["post.target.digest"] = target != null && Digest(target) == version.Hash,
            ["post.current.rev"] = current?.Rev == version.Rev, ["post.current.hash"] = current?.Hash == version.Hash, ["post.base.rev"] = row?.Base?.RemoteRev == version.Rev,
            ["post.base.hash"] = row?.Base?.RemoteHash == version.Hash, ["post.bin.old"] = InBin(name, old) };
        foreach (var (stage, prefix) in stages)
        {
            string label = Path.GetFileName(stage);
            checks[$"pre.prefix:{label}"] = prefix.Length < incoming.Length && incoming.AsSpan().StartsWith(prefix);
            if (incoming.Length > SettingsParser.Load().StreamCopyBufferBytes)
                checks[$"pre.nonempty:{label}"] = prefix.Length > 0;
            checks[$"post.removed:{label}"] = !File.Exists(stage);
            checks[$"post.bin.prefix:{label}"] = InBin(label, prefix);
        }
        if (checks.Values.All(pass => pass)) return;
        var dirty = new List<DirtyKey>();
        await foreach (var key in world.Store.Observed.DirtyKeysAsync(id, default)) dirty.Add(key);
        var cursor = await world.Store.Observed.RemoteCursorAsync(id, default);
        var report = new { pid = Process.MyPid(), checks = string.Join("; ", checks), old = Describe(old), initial = Describe(initial), target = Describe(target), incoming = Describe(incoming),
            stages = string.Join("; ", stages.Select(s => new { name = Path.GetFileName(s.Key), prefix = Describe(s.Value) })), beforeRow, beforeCursor, cursor, fakeCursor = cloud.Snapshot(pair.RemoteRoot).Cursor,
            current, observed = row?.Remote, basis = row?.Base, dirty = string.Join("; ", dirty), itemError = row?.LastError, pairError = pair.LastError, history = string.Join("; ", cloud.History) };
        string evidence = report.ToString()!;
        global::Android.Util.Log.Error("SyncTests", evidence);
        throw new InvalidDataException(evidence, recovery);
    }

    private static byte[]? BytesAt(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;
    private static string Digest(byte[] bytes) { using var hash = new SyncShark.Dropbox.ContentHash(); hash.Append(bytes); return hash.Finish(); }
    private static object? Describe(byte[]? bytes) => bytes == null ? null : new { bytes.Length, hash = Digest(bytes) };

    private sealed class RecordBoundary(Recorded row, Action reached) : IReadOnlyList<Recorded>
    {
        public int Count => 1;
        public Recorded this[int index] => index == 0 ? row : throw new ArgumentOutOfRangeException(nameof(index));
        public IEnumerator<Recorded> GetEnumerator() { yield return row; reached(); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
