using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.LocalFeed;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;

namespace SyncShark.Core.Tests.Act;

/// <summary>An upload holds a file only while it reads its bytes: never during a pause of Dropbox or while the batch is finished.</summary>
internal static class FilesFreeWhileWaitingChecks
{
    private static readonly string[] Names = Enumerable.Range(0, 12).Select(i => $"file{i:00}").ToArray();
    private const FileShare Shared = FileShare.ReadWrite | FileShare.Delete;

    internal static Task BatchOfAPair() => InDirectory(PairBatch);
    internal static Task UploadByHand() => InDirectory(ByHand);
    internal static Task CancelledUploadByHand() => InDirectory(CancelledByHand);
    internal static Task FileOpenElsewhere() => InDirectory(OpenElsewhere);
    internal static Task FileChangedBetweenParts() => InDirectory(ChangedBetweenParts);

    private static async Task InDirectory(Func<string, Task> check)
    {
        var directory = Directory.CreateTempSubdirectory();
        try { await check(directory.FullName); }
        finally { directory.Delete(true); }
    }

    /// <summary>Dropbox for one batch: it asks to slow down at the first file, takes the others and commits them.
    /// It answers one request at a time, so that a file seen open belongs to that request or is held without need.</summary>
    private sealed class Wire : IDisposable
    {
        private readonly string directory;
        private readonly HttpClient http;
        private readonly ConcurrentDictionary<string, string> digests = new();
        private readonly TaskCompletionSource pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SemaphoreSlim one = new(1);
        private int starts;
        internal readonly FakeTimeProvider Clock = new();
        internal readonly DropboxProvider Provider;
        internal readonly List<string> Committed = [];
        internal Func<Task>? Finishing;
        internal int HeldAtOnce, HeldAtFinish;

        internal Wire(string directory)
        {
            this.directory = directory;
            http = new(new ReplyWire(Reply));
            Provider = Provider(BoundApi(http, Clock));
            foreach (var name in Names) File.WriteAllBytes(Path.Combine(directory, name), Content(name));
        }

        // Several blocks, so that a file is seen while it is read; the reader's buffer can be larger than it asked for.
        internal static byte[] Content(string name) =>
            Enumerable.Repeat((byte)name[^1], 4 * SettingsParser.Load().StreamCopyBufferBytes).ToArray();

        private int Held() => Names.Count(name =>
        {
            try { using var alone = File.Open(Path.Combine(directory, name), FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; }
            catch (FileNotFoundException) { return false; }
            catch (IOException) { return true; }
        });

        private sealed class Taken(Action written) : MemoryStream
        {
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
            {
                written();
                return base.WriteAsync(buffer, ct);
            }
        }

        private async Task<HttpResponseMessage> Reply(HttpRequestMessage request, CancellationToken ct)
        {
            await one.WaitAsync(ct);
            try { return await Answer(request, ct); }
            finally { one.Release(); }
        }

        private async Task<HttpResponseMessage> Answer(HttpRequestMessage request, CancellationToken ct)
        {
            void Count() => HeldAtOnce = Math.Max(HeldAtOnce, Held());
            var route = Routes.NameOf(request.RequestUri);
            if (route == DropboxProtocol.CreateFolder)
            {
                using var folder = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                return await Json(JsonSerializer.Serialize(new { metadata = new Dictionary<string, object> { [".tag"] = "folder", ["id"] = "id:to",
                    ["path_display"] = folder.RootElement.GetProperty("path").GetString()! } }));
            }
            if (route == DropboxProtocol.UploadSessionStart)
            {
                Count();
                using var body = new Taken(Count);
                await request.Content!.CopyToAsync(body, ct);
                Count();
                if (++starts == 1)
                {
                    pause.SetResult();
                    return new(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new(TimeSpan.FromSeconds(300)) } };
                }
                using var hash = new ContentHash();
                hash.Append(body.ToArray());
                digests[$"s{starts}"] = hash.Finish();
                return await Json(JsonSerializer.Serialize(new { session_id = $"s{starts}" }));
            }
            Check.Require(route == DropboxProtocol.UploadSessionFinishBatch, "Unexpected request " + route);
            HeldAtFinish = Held();
            if (Finishing != null) await Finishing();
            using var args = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            return await Json(JsonSerializer.Serialize(new { entries = args.RootElement.GetProperty("entries").EnumerateArray().Select(entry =>
            {
                var path = entry.GetProperty("commit").GetProperty("path").GetString()!;
                Committed.Add(PathNames.Name(path));
                return new Dictionary<string, object> { [".tag"] = "success", ["id"] = "id:" + path, ["rev"] = "rev", ["size"] = Content("0").Length,
                    ["client_modified"] = "2025-01-01T00:00:00Z", ["path_display"] = path,
                    ["content_hash"] = digests[entry.GetProperty("cursor").GetProperty("session_id").GetString()!] };
            }).ToArray() }));
        }

        /// <summary>Uses every file during the pause as another program would, then changes three and lets the time pass.</summary>
        internal async Task<(string Written, string Replaced, string Deleted)> UseDuringPause(Task upload)
        {
            await Check.Within("the pause", ct => pause.Task.WaitAsync(ct));
            var held = Held();
            Check.Require(held == 0, $"{held} of {Names.Length} files were kept closed to other programs during the pause");
            string At(string name) => Path.Combine(directory, name);
            foreach (var name in Names)
            {
                File.Move(At(name), At(name) + ".moved");
                File.Move(At(name) + ".moved", At(name));
            }
            var (written, replaced, deleted) = (Names[^1], Names[^2], Names[^3]);
            File.WriteAllText(At(written), "written during the pause");
            File.WriteAllText(At("new"), "saved by replacing");
            File.Move(At("new"), At(replaced), true);
            File.Delete(At(deleted));
            await Check.Within("the end of the upload", async ct =>
            {
                while (!upload.IsCompleted)
                {
                    Clock.AdvanceToNextTimer();
                    await Task.Yield();
                    ct.ThrowIfCancellationRequested();
                }
            });
            await upload;
            Check.Require(HeldAtOnce == 1 && HeldAtFinish == 0, $"{HeldAtOnce} files open at once while one is sent, {HeldAtFinish} while the batch is finished");
            return (written, replaced, deleted);
        }

        public void Dispose()
        {
            http.Dispose();
            one.Dispose();
        }
    }

    private static async Task PairBatch(string directory)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, "root")).FullName;
        using var wire = new Wire(root);
        var pair = LocalWalkChecks.Pair(root);
        await using var db = await Db.OpenAsync(Path.Combine(directory, "fixture.db"), default, wire.Clock);
        await db.Pairs.AddAsync(pair, default);
        LocalFacts? Local(string name) => LocalStat.Read(Path.Combine(root, name));
        ItemRow Row(string name) => db.Pairs.Find(pair.Id, PathNames.Key(name))!;
        await db.Observed.ApplyLocalAsync(pair.Id, Names.Select(name => new LocalSeen(name, Local(name))).ToArray(), null, default);
        var actor = new Actor(pair, () => new(pair, DriveType.Fixed), db.Observed, db.Base, Convergence.PcUser.Device(), new FakeDropbox(wire.Clock),
            wire.Provider, SettingsParser.Load(), new Loop.RepairChecks.Log(), wire.Clock, () => { });
        // What another program does with a file that was sent is seen while Dropbox finishes the batch, and is still there afterwards.
        var (edited, gone) = (Names[2], Names[3]);
        wire.Finishing = async () =>
        {
            File.WriteAllText(Path.Combine(root, edited), "edited after it was sent");
            File.Delete(Path.Combine(root, gone));
            await db.Observed.ApplyLocalAsync(pair.Id, [new(edited, Local(edited)), new(gone, null)], null, default);
        };
        var (written, replaced, deleted) = await wire.UseDuringPause(actor.RunAsync(Names.Select(name => new Step(Op.Upload, Row(name))).ToArray(), true, default));
        string[] changed = [written, replaced, deleted];
        Check.Require(changed.All(name => Row(name) is { Base: null, Tries: 1, LastError: null }), "A file changed during the pause did not fail alone as changed: "
            + string.Join(", ", changed.Select(name => $"{name} {Row(name).Tries} {Row(name).LastError}")));
        Check.Require(Row(Names[0]) is { Base: null, LastError: null }, "The refused file did not wait");
        string[] sent = Names.Except(changed).Where(name => name != Names[0]).ToArray();
        Check.Require(wire.Committed.SequenceEqual(sent) && sent.All(name => Row(name).Base != null), "An unchanged file did not arrive: " + string.Join(", ", wire.Committed));
        Check.Require(Row(gone).Local == null && Row(edited).Local == Local(edited) && Row(edited).Base!.LocalSize != Local(edited)!.Size,
            "A change made while the batch was finished was lost");
    }

    private static async Task ByHand(string directory)
    {
        var source = Directory.CreateDirectory(Path.Combine(directory, "source")).FullName;
        using var wire = new Wire(source);
        var results = new Dictionary<string, WriteResult>();
        var (written, replaced, deleted) = await wire.UseDuringPause(SelectedUpload.Run(new LocalWrites(), source, "/to", null, wire.Provider,
            (path, _, result) => { results.Add(Path.GetFileName(path), result); return Task.CompletedTask; }, error => error.GetType().Name, default));
        Check.Require(new[] { written, replaced }.All(name => results[name] is { Outcome: Outcome.Permanent, Error: nameof(ChangedUnderneathException) })
            && results[deleted] is { Outcome: Outcome.Permanent, Error: nameof(IOException) }, "A file changed during the pause was not reported by its own cause: "
            + string.Join(", ", results.Select(r => $"{r.Key} {r.Value.Outcome} {r.Value.Error}")));
        Check.Require(results.Count == Names.Length + 1 && results[Names[0]].Outcome == Outcome.Transient && results.Count(r => r.Value.Outcome == Outcome.Done) == Names.Length - 3
            && wire.Committed.Count == Names.Length - 4, "An unchanged file did not arrive");
    }

    // A cancel, in the middle of the folder or once all of it was read, closes every file that was handed out, also those the writer never got.
    // Without that, a device that made a copy for the upload would keep it.
    private static async Task CancelledByHand(string directory)
    {
        foreach (var name in Names) File.WriteAllText(Path.Combine(directory, name), name);
        foreach (var last in new[] { 3, Names.Length })
        {
            using var stop = new CancellationTokenSource();
            var files = new HandedOut(new LocalWrites(), count => { if (count == last) stop.Cancel(); });
            var cloud = new FakeDropbox(TimeProvider.System);
            try
            {
                await SelectedUpload.Run(files, directory, "/to", null, cloud, (_, _, _) => Task.CompletedTask, error => error.GetType().Name, stop.Token);
                throw new InvalidDataException("A cancelled upload went on to its end");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            Check.Require(files.Bodies.Count == last && files.Bodies.All(body => !body.CanRead),
                $"{files.Bodies.Count(body => body.CanRead)} of {files.Bodies.Count} files were left open by a cancel at file {last}");
            Check.Require((await cloud.ReadOneAsync("/to/" + Names[0], default)).Facts == null, "A cancelled upload sent a file");
        }
    }

    private sealed class HandedOut(ISelectedFiles files, Action<int> handed) : ISelectedFiles
    {
        internal readonly List<LocalReadStream> Bodies = [];
        public async Task<(LocalFacts Facts, LocalReadStream? Body)?> Read(string source, CancellationToken ct)
        {
            var found = await files.Read(source, ct);
            if (found?.Body is { } body)
            {
                Bodies.Add(body);
                handed(Bodies.Count);
            }
            return found;
        }
        public IDisposable? Hold(string folder, LocalFacts? expected = null) => files.Hold(folder, expected);
        public LocalFacts CreateChild(string directory, string name) => throw new NotSupportedException();
        public void RenameChild(string directory, string oldName, string name, LocalFacts expected) => throw new NotSupportedException();
        public Task<string> Export(string directory, string name, Func<FileStream, Task> fill, CancellationToken ct) => throw new NotSupportedException();
    }

    // A file that is open in another program stays open between two parts, and every program can go on with it. One that another program
    // opens between two parts is not read on: that program can have written since, and Windows promises
    // the time of a write only when the file is closed.
    private static async Task OpenElsewhere(string directory)
    {
        var path = Path.Combine(directory, "file");
        File.WriteAllText(path, "AAAA");
        var expected = LocalStat.Read(path)!;
        var block = new byte[2];
        using (var writer = File.Open(path, FileMode.Open, FileAccess.ReadWrite, Shared))
        using (var reader = new LocalReadStream(() => LocalWrites.SourceFile(path, expected), expected.Size))
        {
            await reader.ReadExactlyAsync(block);
            reader.Release();
            File.Move(path, path + ".moved");
            File.Delete(path + ".moved");
        }
        File.WriteAllText(path, "AAAA");
        expected = LocalStat.Read(path)!;
        using (var reader = new LocalReadStream(() => LocalWrites.SourceFile(path, expected), expected.Size))
        {
            await reader.ReadExactlyAsync(block);
            reader.Release();
            using var writer = File.Open(path, FileMode.Open, FileAccess.ReadWrite, Shared);
            writer.Write("BBBB"u8);
            writer.Flush();
            try
            {
                await reader.ReadExactlyAsync(block);
                throw new InvalidDataException("Two versions were read as one file");
            }
            catch (IOException) when (reader.Failure != null) { }
            Check.Require(LocalErrors.Cause(reader.Failure, TextKey.FailLocalUnreadable) == TextKey.FailLocalInUse
                || reader.Failure is ChangedUnderneathException, "The cause was lost: " + reader.Failure);
        }
    }

    // A program that writes between two parts, keeps the size and sets the old time back does not get two versions joined into one file.
    // A file that is only read there goes on, and one that was read in one part is not looked at again.
    private static async Task ChangedBetweenParts(string directory)
    {
        var path = Path.Combine(directory, "file");
        foreach (var (written, first) in new[] { (true, 2), (false, 2), (true, 4) })
        {
            File.WriteAllText(path, "AAAA");
            var expected = LocalStat.Read(path)!;
            using var reader = new LocalReadStream(() => LocalWrites.SourceFile(path, expected), expected.Size);
            var bytes = new byte[expected.Size];
            await reader.ReadExactlyAsync(bytes.AsMemory(0, first));
            reader.Release();
            if (written)
            {
                // The clock of the file system moves in steps; the write must fall into a later one than the file itself.
                var clock = Path.Combine(directory, "clock");
                do File.WriteAllText(clock, "step"); while (LocalStat.Read(clock)!.MtimeTicks == expected.MtimeTicks);
                using (var writer = File.Open(path, FileMode.Open, FileAccess.ReadWrite)) writer.Write("BBBB"u8);
                File.SetLastWriteTimeUtc(path, new DateTime(expected.MtimeTicks, DateTimeKind.Utc));
            }
            else Check.Require(File.ReadAllText(path) == "AAAA", "The file was not free to be read");
            Check.Require(LocalStat.Read(path) == expected, "The change shows in the facts, so this proves nothing");
            try
            {
                await reader.ReadExactlyAsync(bytes.AsMemory(first));
                Check.Require(!written || first == bytes.Length, "Two versions were read as one file");
            }
            catch (IOException) when (written && first < bytes.Length && reader.Failure is ChangedUnderneathException) { continue; }
            Check.Require(reader.Failure == null && bytes.All(b => b == (byte)'A'), "The file was not read as it was: " + reader.Failure);
        }
    }
}
