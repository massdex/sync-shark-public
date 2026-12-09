using Android.App;
using Android.Database;
using Android.OS;
using Android.Runtime;
using SyncShark.Core.Store;
using Uri = global::Android.Net.Uri;
using Process = global::Android.OS.Process;

namespace SyncShark.Android.Tests;

/// <summary>Hosts crash fixtures in a private process so the instrumentation survives their death.</summary>
[ContentProvider(new[] { CrashProbe.Authority }, Exported = false, Process = ":crash")]
public sealed class CrashProbe : ContentProvider
{
    public CrashProbe() { }
    public CrashProbe(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

    private const string Authority = "io.massdex.syncshark.tests.crash";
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
        var reached = await Task.Run(() => client.Call("arm", boundary, data)) ?? throw new IOException("Crash boundary not reached");
        var pid = reached.GetInt("pid");
        Check.Require(pid > 0 && pid != Process.MyPid(), "Refusing to kill the instrumentation process");
        Process.KillProcess(pid);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
        try { while (true) { timeout.Token.ThrowIfCancellationRequested(); client.Call("ping", null, null); await Task.Yield(); } }
        catch (DeadObjectException) { }
        using var restarted = resolver.AcquireUnstableContentProviderClient(uri)!;
        var result = restarted.Call("recover", boundary, data);
        Check.Require(result != null && result.GetInt("pid") != pid, "Expected a fresh engine process");
    }
    public override Bundle Call(string method, string? boundary, Bundle? extras)
    {
        if (method != "ping")
        {
            var key = Guid.ParseExact(extras!.GetString("key")!, "N").ToString("N");
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var run = Task.Run(() => Exercise(new TestHost(Context!, key), boundary!, method == "recover", reached));
            // Binder.Call is synchronous. An early error must win over a missing boundary signal.
            Task.WhenAny(reached.Task, run).WaitAsync(TimeSpan.FromSeconds(EngineSettings.QuietSeconds)).GetAwaiter().GetResult().GetAwaiter().GetResult();
        }
        var reply = new Bundle(); reply.PutInt("pid", Process.MyPid()); return reply;
    }
    private static async Task Exercise(TestHost world, string boundary, bool recover, TaskCompletionSource reached)
    {
        const string id = "pair", name = "item", remote = "/Parent/item";
        byte[] old = [4], incoming = [6, 7];
        var path = Path.Combine(world.Parent, name);
        bool synced = boundary is "download" or "recycle";
        var initial = synced ? old : incoming;
        var stamp = DateTimeOffset.FromUnixTimeSeconds(1);
        string[] walkLeaves = boundary == "walk" ? ["offline-a", "offline-b"] : [];
        void Freeze() { reached.SetResult(); using var hold = new ManualResetEventSlim(); hold.Wait(); }
        await world.Open(boundary == "walk" && !recover ? observer => new StartupCursorTests.InterruptedWalk(observer, (_, _) => { Freeze(); return Task.CompletedTask; }) : null);
        if (!recover) await world.Add(new(id, [], null, new Dictionary<string, DeletionRecord>()));
        else (world.Accounts[id] = new FakeDropbox(TimeProvider.System)).User.CreateFolder("/Parent");
        var cloud = world.Accounts[id];
        var prior = cloud.User.Create(remote, initial, stamp.ToUnixTimeSeconds());
        if (synced && !recover) { await world.Start(); await world.Settle(); await world.Stop(); await world.Open(); }
        if (synced) Check.Require(world.Definition(id).FirstSyncDone && world.Store.Pairs.Find(id, PathNames.Key(name))?.Base?.RemoteRev == prior.Rev, "No synced base before remote edit");
        var version = synced ? cloud.User.Edit(remote, incoming, prior.Modified + 1) : prior;
        if (recover)
        {
            var stages = Directory.GetFiles(world.Parent).Where(p => StageNames.IsStage(Path.GetFileName(p))).ToArray();
            if (boundary == "download") Check.Require(stages.Length == 1 && File.ReadAllBytes(path).SequenceEqual(old), "Expected orphan stage and unplaced target after kill");
            if (boundary == "record") Check.Require(world.Store.Pairs.Find(id, PathNames.Key(name))?.Base == null, "Half-record survived process death");
            if (boundary == "recycle") Check.Require(!Directory.Exists(path) && !File.Exists(path) && Directory.EnumerateFiles(world.Disk.State, name, SearchOption.AllDirectories).Any(p => File.ReadAllBytes(p).SequenceEqual(old)), "Old bytes not secured before placement");
            await world.Start(); await world.Settle();
            Check.Require(File.ReadAllBytes(path).SequenceEqual(incoming) && stages.All(File.Exists) && world.Store.Pairs.Find(id, PathNames.Key(name))?.Base?.RemoteRev == version.Rev, "Restart did not recover the remote version");
            foreach (var leaf in walkLeaves) Check.Require((await cloud.ReadOneAsync("/Parent/" + leaf, default)).Facts != null, "Restart missed " + leaf);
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
    private sealed class RecordBoundary(Recorded row, Action reached) : IReadOnlyList<Recorded>
    {
        public int Count => 1;
        public Recorded this[int index] => index == 0 ? row : throw new ArgumentOutOfRangeException(nameof(index));
        public IEnumerator<Recorded> GetEnumerator() { yield return row; reached(); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
