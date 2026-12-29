using SyncShark.Android.Storage;
using SyncShark.Dropbox;
using ParcelFileDescriptor = Android.OS.ParcelFileDescriptor;

namespace SyncShark.Android.Tests;

/// <summary>Downloads and uploads by hand on shared storage: nothing of the user or of another program is replaced, published or deleted by mistake.</summary>
internal static class SelectedFilesTests
{
    internal static readonly string[] Scenarios = ["numbered download", "stage changed before the first name", "stage changed between two names",
        "reserved download name", "download folder gone", "failed download leaves nothing", "note of a download", "folder upload",
        "address of a file on disk", "address of a changed file", "address of a file that is not on disk", "address of a hanging file",
        "address of an app that does not answer", "address of a file cut short", "names of addresses", "address of a file its app imitates",
        "address of an imitated file that hangs", "address that turns into an imitated file that hangs"];

    private const string Report = "Report.txt", Second = "Report (2).txt", Third = "Report (3).txt";
    private static readonly byte[] Old = [3, 1], Fresh = [2, 7, 5], Foreign = [4, 9, 6, 8];
    private static readonly DateTimeOffset Written = DateTimeOffset.FromUnixTimeSeconds(1_600_000_000);

    internal static Task Run(TestStorage disk, string scenario, CancellationToken ct) => scenario switch
    {
        "numbered download" => NumberedDownload(disk, ct),
        "stage changed before the first name" => ChangedBeforeTheFirstName(disk, ct),
        "stage changed between two names" => ChangedBetweenNames(disk, ct),
        "reserved download name" => ReservedName(disk, ct),
        "download folder gone" => FolderGone(disk, ct),
        "failed download leaves nothing" => FailedDownload(disk, ct),
        "note of a download" => DownloadNoteCase.Run(disk.Files, disk.Root, Notes(disk), ct),
        "folder upload" => FolderUpload(disk, ct),
        "address of a file on disk" => AddressOnDisk(disk, ct),
        "address of a changed file" => AddressOfChangedFile(disk, ct),
        "address of a file that is not on disk" => AddressNotOnDisk(disk, () => SelectedDocuments.Pipe(Foreign), ct),
        "address of a hanging file" => AddressOfHangingFile(disk, ct),
        "address of an app that does not answer" => AddressOfSilentApp(disk, ct),
        "address of a file cut short" => AddressCutShort(disk, ct),
        "names of addresses" => AddressNames(disk, ct),
        "address of a file its app imitates" => CrashProbe.Imitate(global::Android.App.Application.Context, Foreign, open => AddressNotOnDisk(disk, open, default)),
        "address of an imitated file that hangs" => Unanswered(open => CancelledWhileItHangs(disk, open, _ => File.Exists(SelectedDocuments.ReadBegun), default)),
        "address that turns into an imitated file that hangs" => Unanswered(open => ExchangedForAHangingFile(disk, open, default)),
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null)
    };

    private static Core.Act.AccountActions Actions(FakeDropbox cloud) => new(cloud, cloud, null);

    // Notices a download that replaces a file, reports another name than it wrote, or leaves its stage.
    private static async Task NumberedDownload(TestStorage disk, CancellationToken ct)
    {
        File.WriteAllBytes(Path.Combine(disk.Root, Report), Old);
        var cloud = new FakeDropbox(TimeProvider.System);
        cloud.User.Create("/" + Report, Fresh);
        foreach (var name in new[] { Second, Third })
        {
            var saved = await Actions(cloud).Download(disk.Files, "/" + Report, null, disk.Root, ct);
            Check.Require(Path.GetFileName(saved) == name && File.ReadAllBytes(saved).SequenceEqual(Fresh), "The download reported " + saved);
        }
        RequireOnly(disk.Root, (Report, Old), (Second, Fresh), (Third, Fresh));
    }

    private static string Notes(TestStorage disk) => ResourceNames.DownloadNotes(ResourceNames.DatabasePath(disk.State));

    // Notices a stage that is published or deleted by its name after another program put its own file there, with a cancel and without one, by the download
    // or by the next start.
    private static async Task ChangedBeforeTheFirstName(TestStorage disk, CancellationToken ct)
    {
        foreach (var cancelled in new[] { true, false })
        {
            var folder = Directory.CreateDirectory(Path.Combine(disk.Root, "cancelled " + cancelled)).FullName;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            string? stage = null;
            try
            {
                await ((ISelectedFiles)disk.Files).Export(folder, Report, async file =>
                {
                    await Write(file, ct);
                    stage = Directory.GetFiles(folder).Single(IsStage);
                    Check.Require(File.Exists(Path.Combine(Notes(disk), Path.GetFileName(stage))), "The piece has no note");
                    Replace(stage);
                    if (cancelled) stop.Cancel();
                }, stop.Token);
                throw new InvalidDataException("A replaced stage was published");
            }
            catch (ChangedUnderneathException) { }
            catch (OperationCanceledException) when (cancelled && !ct.IsCancellationRequested) { }
            Core.Act.DownloadNote.Clear(Notes(disk), null);
            Check.Require(File.ReadAllBytes(stage!).SequenceEqual(Foreign) && !File.Exists(Path.Combine(folder, Report)), "The file of the other program was moved, changed or deleted");
        }
    }

    // Notices a changed stage that passes for a taken name, so that a further name is tried, and a foreign file that is published or deleted.
    private static async Task ChangedBetweenNames(TestStorage disk, CancellationToken ct)
    {
        foreach (var replaced in new[] { true, false })
            foreach (var secondTaken in new[] { true, false })
            {
                var folder = Directory.CreateDirectory(Path.Combine(disk.Root, $"replaced {replaced}, second taken {secondTaken}")).FullName;
                File.WriteAllBytes(Path.Combine(folder, Report), Old);
                if (secondTaken) File.WriteAllBytes(Path.Combine(folder, Second), Old);
                var path = StageNames.ForExport(folder);
                var tried = new List<string>();
                try
                {
                    using var stage = new DownloadStage(path, Report, folder, StatxMetadata.Identity(folder));
                    await stage.Fill(file => Write(file, ct));
                    StageNames.PublishFree(Report, leaf =>
                    {
                        tried.Add(leaf);
                        if (tried.Count == 2)
                        {
                            if (replaced) Replace(path);
                            else Append(path);
                        }
                        return stage.TryPublish(Path.Combine(folder, leaf));
                    }, ct);
                    throw new InvalidDataException("A changed stage was published as " + tried[^1]);
                }
                catch (ChangedUnderneathException) { }
                Check.Require(tried.SequenceEqual([Report, Second]), "The names tried: " + string.Join(", ", tried));
                byte[] left = replaced ? Foreign : [.. Fresh, Foreign[0]];
                Check.Require(File.ReadAllBytes(path).SequenceEqual(left) && File.ReadAllBytes(Path.Combine(folder, Report)).SequenceEqual(Old)
                    && (secondTaken ? File.ReadAllBytes(Path.Combine(folder, Second)).SequenceEqual(Old) : !File.Exists(Path.Combine(folder, Second))),
                    "The file of the other program or of the user was moved, changed or deleted");
            }
    }

    // Notices a download under a name that the sweep of a pair would take, and one that is refused only after its bytes came.
    private static async Task ReservedName(TestStorage disk, CancellationToken ct)
    {
        var pair = disk.Pair("pair", disk.Root, "/pair", new([], []), "root", "ns");
        foreach (var name in new[] { Path.GetFileName(StageNames.For(pair)), Path.GetFileName(StageNames.ForExport(disk.Root)) })
        {
            var filled = false;
            try
            {
                await ((ISelectedFiles)disk.Files).Export(disk.Root, name, _ => { filled = true; return Task.CompletedTask; }, ct);
                throw new InvalidDataException("A download got the name of a stage");
            }
            catch (ArgumentException) { }
            Check.Require(!filled, "The name was refused only after the download");
        }
        RequireOnly(disk.Root);
    }

    // Notices a name that is gone with its folder and passes for a taken one, and a download that lands in another folder of the same name.
    private static async Task FolderGone(TestStorage disk, CancellationToken ct)
    {
        foreach (var replaced in new[] { false, true })
        {
            var folder = Directory.CreateDirectory(Path.Combine(disk.Root, "replaced " + replaced)).FullName;
            try
            {
                await ((ISelectedFiles)disk.Files).Export(folder, Report, async file =>
                {
                    await Write(file, ct);
                    Directory.Move(folder, folder + " moved");
                    if (replaced) Directory.CreateDirectory(folder);
                }, ct);
                throw new InvalidDataException("A download into a folder that is gone succeeded");
            }
            catch (ChangedUnderneathException) { }
            Check.Require(Directory.Exists(folder) == replaced && (!replaced || !Directory.EnumerateFileSystemEntries(folder).Any())
                && !File.Exists(Path.Combine(folder + " moved", Report)), "The download was published although its folder was gone");
        }
        var stagePath = StageNames.ForExport(disk.Root);
        var tried = 0;
        try
        {
            using var stage = new DownloadStage(stagePath, Report, disk.Root, StatxMetadata.Identity(disk.Root));
            await stage.Fill(file => Write(file, ct));
            StageNames.PublishFree(Report, leaf =>
            {
                Check.Require(++tried == 1, "A further name was tried in a folder that is gone");
                return stage.TryPublish(Path.Combine(disk.Root, "gone", leaf));
            }, ct);
            throw new InvalidDataException("Published into a folder that is gone");
        }
        catch (ChangedUnderneathException) { }
        Check.Require(!File.Exists(stagePath), "The stage stayed after the error");
    }

    // Notices a failed download that leaves its stage or a part of the file, or that loses the reason; also when it ends by an error or a cancel while
    // its last bytes are still in the buffer of the stream.
    private static async Task FailedDownload(TestStorage disk, CancellationToken ct)
    {
        ISelectedFiles files = disk.Files;
        using (var stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            try
            {
                await files.Export(disk.Root, Report, async file => { await Write(file, ct); stop.Cancel(); }, stop.Token);
                throw new InvalidDataException("A cancelled download was published");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            RequireOnly(disk.Root);
        }
        using (var body = new MemoryStream(Fresh))
        using (var hash = new ContentHash())
        {
            try
            {
                await files.Export(disk.Root, Report, file => ContentDigest.VerifyBody(Report, Fresh.Length, LocalSafetyTests.Remote(Foreign).Hash!, body, hash, file, ct), ct);
                throw new InvalidDataException("Wrong bytes were published");
            }
            catch (ItemFailedException e) when (e.Cause == TextKey.DownloadHashMismatch) { }
            RequireOnly(disk.Root);
        }
        try
        {
            await files.Export(disk.Root, Report, async file =>
            {
                await Write(file, ct);
                throw new IOException("Full", global::Android.Systems.OsConstants.Enospc);
            }, ct);
            throw new InvalidDataException("A download onto a full volume was published");
        }
        catch (InsufficientSpaceException) { }
        RequireOnly(disk.Root);
        foreach (var end in new Exception[] { new IOException("The connection was lost"), new OperationCanceledException() })
        {
            try
            {
                await files.Export(disk.Root, Report, async file => { await file.WriteAsync(Fresh, ct); throw end; }, ct);
                throw new InvalidDataException("A part of a download was published");
            }
            catch (Exception error) when (error == end) { }
            RequireOnly(disk.Root);
        }
    }

    // Notices a folder that does not arrive whole, a file in Dropbox that is replaced, and a folder that was exchanged before it is listed.
    private static async Task FolderUpload(TestStorage disk, CancellationToken ct)
    {
        const string picked = "/Picked";
        var folder = Directory.CreateDirectory(Path.Combine(disk.Root, "Picked")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        Directory.CreateDirectory(Path.Combine(folder, "empty"));
        File.WriteAllBytes(Path.Combine(folder, Report), Old);
        File.WriteAllBytes(Path.Combine(folder, "sub", Report), Fresh);
        var cloud = new FakeDropbox(TimeProvider.System);
        async Task<Dictionary<string, WriteResult>> Upload(string source, string to)
        {
            var results = new Dictionary<string, WriteResult>();
            await Actions(cloud).Upload(disk.Files, source, to, null, (_, destination, result) =>
            {
                results.Add(destination, result);
                return Task.CompletedTask;
            }, error => error.GetType().Name, ct);
            return results;
        }
        var all = await Upload(folder, picked);
        string[] done = [picked, picked + "/" + Report, picked + "/sub", picked + "/sub/" + Report, picked + "/empty"];
        Check.Require(all.Count == done.Length && done.All(to => all.TryGetValue(to, out var result) && result.Outcome == Outcome.Done),
            "The folder arrived as " + string.Join(", ", all.Select(r => $"{r.Key} {r.Value.Outcome} {r.Value.Error}")));
        async Task<RemoteFacts?> InDropbox(string path) => (await cloud.ReadOneAsync(path, ct)).Facts;
        Check.Require((await InDropbox(done[1]))?.Hash == LocalSafetyTests.Remote(Old).Hash
            && (await InDropbox(done[3]))?.Hash == LocalSafetyTests.Remote(Fresh).Hash, "Dropbox does not hold what the folder held");
        var taken = await Upload(Path.Combine(folder, "sub", Report), done[1]);
        Check.Require(taken.Single().Value.Outcome == Outcome.Changed && (await InDropbox(done[1]))?.Hash == LocalSafetyTests.Remote(Old).Hash, "An upload replaced a file in Dropbox");
        ISelectedFiles files = disk.Files;
        var facts = LocalInventory.Read(folder)!;
        Check.Require(files.Hold(folder, facts) == null, "The same folder was refused");
        Directory.Move(folder, folder + " moved");
        Directory.CreateDirectory(folder);
        try
        {
            files.Hold(folder, facts);
            throw new InvalidDataException("Another folder passed for the picked one");
        }
        catch (ChangedUnderneathException) { }
    }

    // Notices a file on disk that is copied, a part that is read twice or left out after a release, and a wrong size, date or name in Dropbox.
    private static async Task AddressOnDisk(TestStorage disk, CancellationToken ct)
    {
        var path = Path.Combine(disk.Root, Report);
        File.WriteAllBytes(path, Foreign);
        File.SetLastWriteTimeUtc(path, Written.UtcDateTime);
        var address = SelectedDocuments.Serve(new(Report, Foreign.Length, null, () => SelectedDocuments.OnDisk(path)));
        var copies = Copies();
        var (facts, body) = await Picked(disk, address, ct);
        using (body)
        {
            Check.Require(facts == LocalInventory.Read(path), "The facts are not those of the file: " + facts);
            var read = new byte[Foreign.Length];
            for (var i = 0; i < read.Length; i++)
            {
                await body.ReadExactlyAsync(read.AsMemory(i, 1), ct);
                Check.Require(Copies().SequenceEqual(copies), "A file on disk was copied");
                body.Release();
            }
            Check.Require(await body.ReadAsync(new byte[1], ct) == 0 && read.SequenceEqual(Foreign), "The parts are not the file");
        }
        var cloud = new FakeDropbox(TimeProvider.System);
        await RequireSent(disk, cloud, address, Report, Foreign, ct);
        Check.Require((await cloud.ReadOneAsync("/" + Report, ct)).Facts!.Modified == Written.ToUnixTimeSeconds(), "Dropbox does not have the date of the file");
    }

    // Notices two versions that are joined into one upload: a file exchanged or edited after it was picked, before the first part or between two. The
    // size and the time of writing stay the same, so only the number of the file or the time of its last change tells it.
    private static async Task AddressOfChangedFile(TestStorage disk, CancellationToken ct)
    {
        foreach (var exchanged in new[] { true, false })
            foreach (var between in new[] { true, false })
            {
                var path = Path.Combine(disk.Root, $"exchanged {exchanged}, between {between}");
                File.WriteAllBytes(path, Fresh);
                File.SetLastWriteTimeUtc(path, Written.UtcDateTime);
                var address = SelectedDocuments.Serve(new(Report, null, null, () => SelectedDocuments.OnDisk(path)));
                var (facts, body) = await Picked(disk, address, ct);
                using var opened = body;
                if (between)
                {
                    await body.ReadExactlyAsync(new byte[1], ct);
                    body.Release();
                }
                var before = StatxMetadata.Stamp(path);
                if (exchanged) File.Move(path, path + ".original");
                do // The clock of the file system can stand still between two quick writes.
                {
                    ct.ThrowIfCancellationRequested();
                    File.WriteAllBytes(path, [5, 7, 2]);
                    File.SetLastWriteTimeUtc(path, Written.UtcDateTime);
                } while (StatxMetadata.Stamp(path) == before);
                Check.Require((LocalInventory.Read(path) == facts) == !exchanged, "The change is not the one this test is about");
                try
                {
                    await body.ReadExactlyAsync(new byte[1], ct);
                    throw new InvalidDataException("A changed file was read on");
                }
                catch (IOException) { }
                Check.Require(body.Failure is ChangedUnderneathException { Path: Report }, "The reason is " + body.Failure);
            }
    }

    // Notices a file that can be read only once and is not copied, a copy that is gone at a release between two parts, one that stays after success,
    // refusal or an upload that never read it, and a size or date that is made up although the app states it.
    private static async Task AddressNotOnDisk(TestStorage disk, Func<ParcelFileDescriptor> open, CancellationToken ct)
    {
        var copies = Copies();
        foreach (var stated in new[] { true, false })
        {
            var address = SelectedDocuments.Serve(new(Report, stated ? Foreign.Length : null, stated ? Written.ToUnixTimeMilliseconds() : null, open));
            var start = DateTime.UtcNow.Ticks;
            var (facts, body) = await Picked(disk, address, ct);
            using (body)
            {
                Check.Require(facts.Size == Foreign.Length && (stated ? facts.MtimeTicks == Written.UtcTicks : facts.MtimeTicks >= start && facts.MtimeTicks <= DateTime.UtcNow.Ticks),
                    "The facts are " + facts);
                var read = new byte[Foreign.Length];
                await body.ReadExactlyAsync(read.AsMemory(0, 1), ct);
                body.Release();
                Check.Require(Copies().Except(copies).Count() == 1, "The copy is not there between two parts");
                body.Position = 0; // As after a broken part.
                await body.ReadExactlyAsync(read, ct);
                Check.Require(await body.ReadAsync(new byte[1], ct) == 0 && read.SequenceEqual(Foreign), "The copy is not the file");
            }
            Check.Require(Copies().SequenceEqual(copies), "The copy stayed after the upload let go of it");
            var cloud = new FakeDropbox(TimeProvider.System);
            await RequireSent(disk, cloud, address, Report, Foreign, ct);
            Check.Require(Copies().SequenceEqual(copies), "The copy stayed after the upload");
            var taken = await Send(disk, cloud, address, "/" + Report, ct);
            Check.Require(taken.Result.Outcome == Outcome.Changed && Copies().SequenceEqual(copies), "The copy stayed after a refused upload");
        }
    }

    private static async Task AddressOfHangingFile(TestStorage disk, CancellationToken ct)
    {
        var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try { await CancelledWhileItHangs(disk, () => SelectedDocuments.Pipe(Fresh, end: end.Task), made => made.Any(copy => new FileInfo(copy).Length == Fresh.Length), ct); }
        finally { end.SetResult(); }
    }

    // The mark of an earlier run would pass for a read of this one.
    private static async Task Unanswered(Func<Func<ParcelFileDescriptor>, Task> use)
    {
        File.Delete(SelectedDocuments.ReadBegun);
        try { await CrashProbe.Imitate(global::Android.App.Application.Context, SelectedDocuments.Unanswered, use); }
        finally { File.Delete(SelectedDocuments.ReadBegun); }
    }

    // Notices a file that is read before it is refused: its app gave a file on disk when it was picked and never answers a read of this one.
    private static async Task ExchangedForAHangingFile(TestStorage disk, Func<ParcelFileDescriptor> open, CancellationToken ct)
    {
        var path = Path.Combine(disk.Root, Report);
        File.WriteAllBytes(path, SelectedDocuments.Unanswered);
        var picked = false;
        var (_, body) = await Picked(disk, SelectedDocuments.Serve(new(Report, null, null, () =>
        {
            if (picked) return open();
            picked = true;
            return SelectedDocuments.OnDisk(path);
        })), ct);
        using var opened = body;
        try
        {
            await body.ReadExactlyAsync(new byte[1], ct);
            throw new InvalidDataException("Another file was read on");
        }
        catch (IOException) { }
        Check.Require(body.Failure is ChangedUnderneathException { Path: Report } && !File.Exists(SelectedDocuments.ReadBegun), "The other file was read, or the reason is " + body.Failure);
    }

    // Notices a cancel that waits for an app that gives nothing more, and one that leaves the copy. The cancel comes once the new copies, or a mark, show that the app was read.
    private static async Task CancelledWhileItHangs(TestStorage disk, Func<ParcelFileDescriptor> open, Func<IEnumerable<string>, bool> hangs, CancellationToken ct)
    {
        var copies = Copies();
        var address = SelectedDocuments.Serve(new(Report, null, null, open));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var cloud = new FakeDropbox(TimeProvider.System);
        var sending = Task.Run(() => Send(disk, cloud, address, "/" + Report, stop.Token), ct);
        while (!hangs(Copies().Except(copies)))
        {
            ct.ThrowIfCancellationRequested();
            Check.Require(!sending.IsCompleted, "The upload ended before its file did");
            await Task.Yield();
        }
        stop.Cancel();
        await RequireCancelled(sending, ct);
        Check.Require(Copies().SequenceEqual(copies) && cloud.History.Count == 0, "The cancelled upload left its copy or reached Dropbox");
    }

    // Notices a cancel that does not reach an app which is asked about its file and has not answered, and one that passes for a file that failed.
    private static async Task AddressOfSilentApp(TestStorage disk, CancellationToken ct)
    {
        var asked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var told = new ManualResetEventSlim();
        var address = SelectedDocuments.Serve(new(Report, null, null, () => SelectedDocuments.Pipe(Fresh), signal =>
        {
            if (signal != null) signal.CancelEvent += (_, _) => told.Set();
            asked.TrySetResult(signal != null);
            if (signal == null) return; // Nothing could end the wait.
            told.Wait(ct);
            signal.ThrowIfCanceled();
        }));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var cloud = new FakeDropbox(TimeProvider.System);
        var sending = Task.Run(() => Send(disk, cloud, address, "/" + Report, stop.Token), ct); // The question holds its thread.
        Check.Require(await asked.Task.WaitAsync(ct), "The app was asked without a way to hear of a cancel");
        stop.Cancel();
        await RequireCancelled(sending, ct);
        Check.Require(cloud.History.Count == 0, "The cancelled upload reached Dropbox");
    }

    private static async Task RequireCancelled(Task sending, CancellationToken ct)
    {
        try
        {
            await sending.WaitAsync(ct);
            throw new InvalidDataException("A cancelled upload went on");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
    }

    // R1. Notices a copy or a file on disk that is uploaded although it is not the file the app spoke of: the app states a larger or a smaller size, or
    // it reports a failure at the end of the pipe.
    private static async Task AddressCutShort(TestStorage disk, CancellationToken ct)
    {
        var copies = Copies();
        var path = Path.Combine(disk.Root, Report);
        File.WriteAllBytes(path, Fresh);
        foreach (var document in new SelectedDocuments.Document[]
            { new(Report, Fresh.Length + 1, null, () => SelectedDocuments.Pipe(Fresh)), new(Report, Fresh.Length - 1, null, () => SelectedDocuments.Pipe(Fresh)),
                new(Report, Fresh.Length + 1, null, () => SelectedDocuments.OnDisk(path)), new(Report, Fresh.Length - 1, null, () => SelectedDocuments.OnDisk(path)),
                new(Report, null, null, () => SelectedDocuments.Pipe(Fresh, "The connection was lost")) })
        {
            var cloud = new FakeDropbox(TimeProvider.System);
            var (_, result, _) = await Send(disk, cloud, SelectedDocuments.Serve(document), "/" + Report, ct);
            Check.Require(result.Outcome == Outcome.Permanent && cloud.History.Count == 0 && Copies().SequenceEqual(copies), "A file of another length was uploaded, or a part: " + result);
        }
    }

    // R2. Notices a file that gets the number of its address for a name, an address in a message or its causes, a Retry that does not find the file by
    // its address or mixes up two files of one name, and a name that would lead into another folder.
    private static async Task AddressNames(TestStorage disk, CancellationToken ct)
    {
        var refuses = true;
        var addresses = new string[2];
        addresses[0] = SelectedDocuments.Serve(new(Report, null, null, () => SelectedDocuments.Pipe(Fresh)));
        addresses[1] = SelectedDocuments.Serve(new(Report, null, null,
            () => refuses ? throw new Java.Lang.SecurityException("No access to " + addresses[1]) : SelectedDocuments.Pipe(Foreign)));
        ISelectedFiles files = disk.Files;
        var cloud = new FakeDropbox(TimeProvider.System);
        foreach (var address in addresses)
            Check.Require(files.Source(address) == address && SelectedFiles.Describe(address).Name == Report, "The file is not known by its address and named by its app");
        await RequireSent(disk, cloud, addresses[0], "first/" + Report, Fresh, ct);
        var failed = await Send(disk, cloud, addresses[1], "/second/" + Report, ct);
        Check.Require(failed.Source == addresses[1] && failed.Result.Outcome == Outcome.Permanent && failed.Error is { } error
            && error.Message.Contains(Report, StringComparison.Ordinal) && !error.ToString().Contains(ContentResolver.SchemeContent + ":", StringComparison.Ordinal),
            "The failure is " + failed);
        refuses = false;
        await RequireSent(disk, cloud, failed.Source, "second/" + Report, Foreign, ct);
        foreach (var name in new[] { "other/" + Report, "..", null })
            try
            {
                SelectedFiles.Describe(SelectedDocuments.Serve(new(name, null, null, () => SelectedDocuments.Pipe(Fresh))));
                throw new InvalidDataException("Taken for the name of a file: " + name);
            }
            catch (ArgumentException) { }
    }

    private static async Task<(LocalFacts Facts, LocalReadStream Body)> Picked(TestStorage disk, string address, CancellationToken ct)
    {
        ISelectedFiles files = disk.Files;
        var (facts, body) = await files.Read(files.Source(address)!, ct) ?? throw new FileNotFoundException(address);
        return (facts, body!);
    }

    private static async Task<(string Source, WriteResult Result, Exception? Error)> Send(TestStorage disk, FakeDropbox cloud, string address, string to, CancellationToken ct)
    {
        Exception? failure = null;
        var results = new List<(string, WriteResult)>();
        await Actions(cloud).Upload(disk.Files, address, to, null, (picked, _, answer) =>
        {
            results.Add((picked, answer));
            return Task.CompletedTask;
        }, error => (failure = error).Message, ct);
        var (source, result) = results.Single();
        return (source, result, failure);
    }

    private static async Task RequireSent(TestStorage disk, FakeDropbox cloud, string address, string to, byte[] bytes, CancellationToken ct)
    {
        var sent = await Send(disk, cloud, address, "/" + to, ct);
        Check.Require(sent.Result.Outcome == Outcome.Done && (await cloud.ReadOneAsync("/" + to, ct)).Facts?.Hash == LocalSafetyTests.Remote(bytes).Hash,
            "Dropbox does not hold the file: " + sent);
    }

    // The copies of files that are not on disk, in the app's cache.
    private static string[] Copies() => Directory.EnumerateFiles(global::Android.App.Application.Context.CacheDir!.AbsolutePath)
        .Where(path => Guid.TryParseExact(Path.GetFileName(path), ResourceNames.IdFormat, out _)).Order(StringComparer.Ordinal).ToArray();

    private static bool IsStage(string path) => StageNames.IsStage(Path.GetFileName(path));

    private static async Task Write(FileStream file, CancellationToken ct)
    {
        await file.WriteAsync(Fresh, ct);
        file.Flush(true);
    }

    private static void Replace(string stage)
    {
        File.Move(stage, stage + ".original");
        File.WriteAllBytes(stage, Foreign);
    }

    private static void Append(string stage)
    {
        using var other = new Java.IO.RandomAccessFile(stage, "rw"); // Takes no lock, as another app would not.
        other.Seek(other.Length());
        other.Write(Foreign[0]);
        other.Close();
    }

    private static void RequireOnly(string folder, params (string Name, byte[] Bytes)[] expected)
    {
        var names = Directory.EnumerateFileSystemEntries(folder).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal).ToArray();
        Check.Require(names.SequenceEqual(expected.Select(e => e.Name).Order(StringComparer.Ordinal)), "The folder holds " + string.Join(", ", names));
        foreach (var (name, bytes) in expected)
            Check.Require(File.ReadAllBytes(Path.Combine(folder, name)).SequenceEqual(bytes), "Changed: " + name);
    }
}
