using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class HostChecks
{
    // The command must have completed when it renders its own full terminal record. Cancelling at
    // the next quiet heartbeat catches an unrecognized producer start without leaving CI waiting forever.
    private sealed class Output(CancellationTokenSource client) : StringWriter
    {
        public override Task WriteLineAsync(ReadOnlyMemory<char> value, CancellationToken ct = default)
        {
            if (value.Span.SequenceEqual(Text.Get(TextKey.StatusStillWorking, (TextArg.Name, Text.Get(TextKey.StageRepair)))) && ToString().Contains("local=1; remote=1"))
                client.Cancel();
            return base.WriteLineAsync(value, ct);
        }
    }
    public static async Task Run()
    {
        Probe? probe = null;
        await using var f = new HostContractChecks.Fixture(cloud => probe = new Probe(cloud)); await f.Start(); await f.Call(0,"pause");
        var a = await f.Add("A"); var b = await f.Add("B"); await f.Call(0,"resume"); await f.Call(0,"pause","--pair",b.Id);
        await f.Call(2,"repair","--pair",b.Id);
        Check.Require(f.Providers == 1, "Pairs on one account constructed separate providers");
        var logs = Path.Combine(f.Folder.FullName, ResourceNames.LogsFolder);
        string[] Runs(string id) => Directory.GetFiles(logs, id + ResourceNames.LogNameSeparator + ResourceNames.LogPattern);
        var runA = Runs(a.Id).Single(); await f.Call(0,"resume","--pair",b.Id);
        await f.Call(0,"pairs","disable","--pair",b.Id); await f.Call(0,"pairs","enable","--pair",b.Id);
        Check.Require(Runs(a.Id).SequenceEqual([runA]) && Runs(b.Id).Length == 3, "Pair enable restarted an unrelated loop");
        await Idle(a.Id); await Idle(b.Id);
        var commands = new Commands(); var args = new[] {"repair", "--pair", a.Id};
        // Hold the range root read. A full request arriving here cannot finish on the range end.
        async Task Range(string rel, bool ignored)
        {
            var db = f.Host.Store!;
            await using (var session = await db.Observed.OpenRepairAsync(a.Id, false, PathNames.Key(rel), default)) {
                await session.AddUnreadAsync(rel, false, false, default); await session.MergeAsync(true, false, default);
            }
            if (ignored) await f.Call(0, "ignore", "--pair", a.Id, "--rel", rel);
            var hold = probe!.Hold(nameof(IRemoteReader.ReadOneAsync));
            await f.Call(0, "retry", "--pair", a.Id, "--rel", rel);
            var path = await hold.Entered.Task;
            try { Check.Require(PathNames.Same(path, PathNames.RootedDropboxPath(a.RemoteRoot, rel)), "Retry requested a different range"); }
            finally { if (ignored) hold.Release.TrySetResult(); }
            if (ignored) { await Idle(a.Id); return; }
            using var client = new CancellationTokenSource(); using var output = new Output(client);
            var waiting = commands.ExecuteAsync(args, f.Host, output, TextWriter.Null, client.Token);
            var full = probe.Hold(nameof(IRemoteReader.ListAsync)); hold.Release.TrySetResult();
            var next = await Task.WhenAny(full.Entered.Task, waiting);
            try { Check.Require(next == full.Entered.Task && !waiting.IsCompleted, "Range completion released a full Repair waiter"); }
            finally { full.Release.TrySetResult(); }
            Check.Require(await waiting == 0 && output.ToString().Contains("local=1; remote=1"), "Full InProgress/Ended pair did not complete the command");
            await Idle(a.Id);
        }
        // Seed only the store: neither filesystem nor remote feed can wake this idle pair.
        var store = f.Host.Store!.Observed;
        const string quiet = "quiet-read-row";
        await store.ApplyLocalAsync(a.Id, [new(quiet, new LocalFacts(false, 1, 1, 1))], null, default);

        var due = probe!.Hold(nameof(IRemoteReader.ReadOneAsync));
        await f.Call(0,"retry","--pair",a.Id,"--rel",quiet);
        try { Check.Require(PathNames.Same(await due.Entered.Task, PathNames.RootedDropboxPath(a.RemoteRoot, quiet)), "Quiet read row waited for a feed event or requested the wrong range"); }
        finally { due.Release.TrySetResult(); }
        await Idle(a.Id);
        await Range("unread", false); await Range("ignored", true);
        var depart = probe!.Hold(nameof(IRemoteReader.ListAsync)); using (var client = new CancellationTokenSource()) {
            var waiting = commands.ExecuteAsync(args, f.Host, TextWriter.Null, TextWriter.Null, client.Token); await depart.Entered.Task;
            client.Cancel(); try { await waiting; throw new InvalidDataException("Client departure retained the waiter"); }
            catch (OperationCanceledException) when (client.IsCancellationRequested) { }
            Check.Require(f.Host.Progress(a.Id)?.Phase == PairPhase.Repairing, "Client departure stopped the pair"); depart.Release.TrySetResult();
        }
        await Idle(a.Id);
        await f.Call(0, "pairs", "exclude", "--pair", a.Id, "--side", "local", "--rel", "Later");
        await f.Call(0, "pairs", "include", "--pair", a.Id, "--side", "local", "--rel", "Later");
        await Idle(a.Id);
        var interrupt = probe.Hold(nameof(IRemoteReader.ListAsync));
        var paused = f.Call(1,args); await interrupt.Entered.Task; await f.Call(0,"pause","--pair",a.Id); await paused;
        var beforeResume = probe.Lists; await f.Call(0,"resume","--pair",a.Id); await Idle(a.Id);
        Check.Require(probe.Lists == beforeResume, "Resume unexpectedly listed the pair");
        f.Cloud.Faults.Add(new(nameof(f.Cloud.ListAsync),0,1,FaultKind.ListingFailed));
        var partial = await f.Call(1,args); Check.Require(partial.Contains("remote=0"), "A failed side returned before its terminal summary");
        async Task Idle(string id) { while (f.Host.Progress(id)?.Phase != PairPhase.Idle) await Task.Yield(); }
    }
    private sealed class Probe(FakeDropbox cloud) : IRemoteReader
    {
        internal sealed record Barrier(TaskCompletionSource<string> Entered, TaskCompletionSource Release);
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Barrier> held = new();
        internal Barrier Hold(string call) => held[call] = new(new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously));
        private async Task Pass(string call, string path, CancellationToken ct)
        {
            if (held.TryRemove(call, out var barrier)) { barrier.Entered.SetResult(path); await barrier.Release.Task.WaitAsync(ct); }
        }
        internal int Lists;
        public string Provider => cloud.Provider;
        public (TimeSpan Offset, TimeSpan Uncertainty)? Clock => cloud.Clock;
        public Task<(string FolderId, string NamespaceId)> RootIdAsync(string path, CancellationToken ct) => cloud.RootIdAsync(path, ct);
        public async Task<RemoteSeen> ReadOneAsync(string path, CancellationToken ct) { await Pass(nameof(ReadOneAsync),path,ct); return await cloud.ReadOneAsync(path,ct); }
        public async IAsyncEnumerable<RemotePage> ListAsync(string path, bool deleted, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) {
            Interlocked.Increment(ref Lists); await Pass(nameof(ListAsync),path,ct); await foreach (var page in cloud.ListAsync(path,deleted,ct)) yield return page;
        }
        public Task<RemotePage> ContinueAsync(string cursor,CancellationToken ct) => cloud.ContinueAsync(cursor,ct);
        public Task<bool> WaitForChangeAsync(string cursor,CancellationToken ct) => cloud.WaitForChangeAsync(cursor,ct);
        public Task<DeletionRecord?> LastDeletionAsync(string path,CancellationToken ct) => cloud.LastDeletionAsync(path,ct);
        public Task<Stream> DownloadAsync(string path,string rev,CancellationToken ct) => cloud.DownloadAsync(path,rev,ct);
        public IContentHash NewHash() => cloud.NewHash();
    }
}
