using SyncShark.Cases.Tests.Convergence;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Host;
using SyncShark.Core.Tests.LocalFeed;
using SyncShark.Host;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
namespace SyncShark.Core.Tests.Dropbox;

internal static class AccountFilesChecks
{
    private static async Task RouteFiles(HostApi api, string account,
        HostContractChecks.Fixture fixture, List<string> calls)
    {
        const string method = "dropbox.api";
        var generation = fixture.Host.Changes.Generation;
        var list = await api.Call("dropbox.routes", new DropboxRoutes("TEMPORARY_LINK"));
        var dry = new DropboxCall("absent", DropboxProtocol.Upload, true, "@missing");
        Check.Require(list.Value is JsonElement rows && rows.GetProperty("count").GetInt32() == 1 &&
            (await api.Call(method, dry)).Refusal == TextKey.DropboxConfirm &&
            (await api.Call(method, new
            {
                account,
                route = DropboxProtocol.Delete
            })).Status == ApiResult.Invalid &&
            (await api.Call(method, new DropboxCall(account, DropboxProtocol.Upload, false,
                In: "relative"))).Status == ApiResult.Invalid &&
            (await api.Call(method, new DropboxCall(account, "oauth2/token",
                false))).Status == ApiResult.Invalid &&
            (await api.Call(method, new DropboxCall(account, DropboxProtocol.Download,
                true))).Status == ApiResult.Invalid &&
            (await api.Call(method, new DropboxCall(account, DropboxProtocol.GetMetadata, true,
                """{"a":1,"a":2}"""))).Status == ApiResult.Invalid &&
            (await api.Call(ApiWire.CallFrame(method, dry, "stale"),
                default)).Status == ApiResult.Stale && fixture.Providers == 0 && calls.Count == 0,
            "Invalid or unconfirmed route touched a provider");
        var absent = await api.Call(method,
            new DropboxCall("absent", DropboxProtocol.GetMetadata, true));
        Check.Require(absent is { Status: ApiResult.Absent, Refusal: TextKey.AccountMissing }
            && calls.Count == 0, $"A route of an account that is not connected answered {absent}");
        foreach (var route in new[] { DropboxProtocol.DeleteBatch,
            DropboxProtocol.CreateFolderBatch, DropboxProtocol.Thumbnails })
        {
            var items = Enumerable.Repeat("/File", Routes.MaxEntries(route) + 1);
            var body = route == DropboxProtocol.CreateFolderBatch ? JsonSerializer.Serialize(new
            {
                paths = items
            }) :
                JsonSerializer.Serialize(new
                {
                    entries = items.Select(path => new { path })
                });
            var result = await api.Call(method, new DropboxCall(account, route, false, body));
            Check.Require(result.Status == ApiResult.Refused
                && result.ShownReason() == Text.Get(TextKey.DropboxBatchTooLarge)
                && calls.Count == 0,
                "Oversized batch was sent, split or refused without a reason");
        }
        var read = new DropboxCall(account, DropboxProtocol.TemporaryLink, true);
        Check.Require((await api.Call(method, read)).IsOk() && fixture.Host.Changes.Generation == generation
            && calls.SequenceEqual([DropboxProtocol.TemporaryLink]),
            "Read needed confirmation, notified a watcher or did extra work");
        calls.Clear();
        var path = Path.Combine(fixture.Folder.FullName, "chosen.txt");
        await File.WriteAllTextAsync(path, "{}");
        var atLimit = JsonSerializer.Serialize(new
        {
            num_sessions = Routes.MaxEntries("files/upload_session/start_batch")
        });
        Check.Require((await api.Call(method,
            new DropboxCall(account, "files/upload_session/start_batch", false, atLimit))).IsOk()
            && calls.SequenceEqual(["files/upload_session/start_batch"]),
            "start_batch at its limit was not sent");
        calls.Clear();
        var overStart = JsonSerializer.Serialize(new
        {
            num_sessions = Routes.MaxEntries("files/upload_session/start_batch") + 1
        });
        var refusedStart = await api.Call(method,
            new DropboxCall(account, "files/upload_session/start_batch", false, overStart));
        Check.Require(refusedStart.Status == ApiResult.Refused
            && refusedStart.ShownReason() == Text.Get(TextKey.DropboxBatchTooLarge) && calls.Count == 0,
            "Oversized start_batch was sent or refused without a reason");
        // Dropbox documents at most 500 entries for one append_batch.
        Task<ApiResult> Append(int count) => api.Call(method, new DropboxCall(account,
            "files/upload_session/append_batch", false, JsonSerializer.Serialize(new
            {
                entries = Enumerable.Repeat(new { cursor = new { session_id = "s", offset = 0 } }, count)
            }), In: path));
        var fullAppend = await Append(500);
        Check.Require(fullAppend.IsOk() && fullAppend.Value is JsonElement appended
            && appended.GetProperty("received").GetInt32() == 500
            && calls.SequenceEqual(["files/upload_session/append_batch"]),
            $"append_batch at its limit was not sent once as a whole: {fullAppend.Status}, {calls.Count} calls");
        calls.Clear();
        var refusedAppend = await Append(501);
        Check.Require(refusedAppend.Status == ApiResult.Refused
            && refusedAppend.ShownReason() == Text.Get(TextKey.DropboxBatchTooLarge) && calls.Count == 0,
            "Oversized append_batch was sent or refused without a reason");
        var upload = await api.Call(method,
            new DropboxCall(account, DropboxProtocol.Upload, false, "@" + path, In: path));
        var download = await api.Call(method,
            new DropboxCall(account, "files/get_thumbnail_v2", true, Out: path));
        var export = await api.Call(method, read with
        {
            Out = path
        });
        Check.Require(upload.Value is JsonElement sent
            && sent.GetProperty("content").GetString() == "{}" &&
            download.Value is JsonElement saved
                && saved.GetProperty("result").GetProperty("bytes").GetInt64() == 5 &&
            ContentHash.IsValid(saved.GetProperty("result").GetProperty("contentHash")
                .GetString()!) &&
            saved.GetProperty("result").GetProperty("metadata").GetProperty("content_hash")
                .GetString() == "source" &&
            await File.ReadAllTextAsync(saved.GetProperty("path").GetString()!) == "image"
                && await File.ReadAllTextAsync(path) == "{}" &&
            export.Value is JsonElement output
                && (await File.ReadAllTextAsync(output.GetProperty("path").GetString()!))
                .Contains("video"),
            "Upload, thumbnail digest, collision or RPC export failed");
    }

    private static async Task RouteInputs(HostApi api, string account, DirectoryInfo folder,
        List<string> calls)
    {
        const string method = "dropbox.api";
        async Task Reject(string path)
        {
            var before = calls.Count;
            var body = await api.Call(method,
                new DropboxCall(account, DropboxProtocol.TemporaryLink, true, "@" + path));
            var input = await api.Call(method,
                new DropboxCall(account, DropboxProtocol.Upload, false, In: path));
            Check.Require(body.Status == ApiResult.Failed
                && body.Refusal == TextKey.RequestFailed &&
                input.Status == ApiResult.Failed && input.Refusal == TextKey.RequestFailed
                    && calls.Count == before,
                "Unsupported route input reached the provider or changed its refusal");
        }
        const string argument = """{"path":"/file"}""";
        async Task Accept(string path)
        {
            var upload = await api.Call(method,
                new DropboxCall(account, DropboxProtocol.Upload, false, "@" + path, In: path));
            Check.Require(upload.IsOk() && upload.Value is JsonElement sent
                && sent.GetProperty("content").GetString() == argument &&
                sent.GetProperty("argument").GetString() == argument,
                "Resident route inputs were not sent");
        }
        using var pc = new Convergence.PcUser();
        Directory.CreateDirectory(pc.At("real"));
        await File.WriteAllTextAsync(pc.At("real/file"), argument);
        pc.Junction("", "alias", "real");
        await Reject(Path.Combine(pc.Root, "alias", "file"));
        await Reject(pc.At("missing"));
        await Reject(pc.At("real"));
        await Reject(pc.At("alias"));
        pc.Apply("", new("", Side.Local, StimulusKind.HardLink, "real/file", "other"));
        await Accept(pc.At("other"));

        var root = folder.CreateSubdirectory("cloud").FullName;
        if (!PlaceholdersChecks.RegistrationAvailable(root, nameof(AccountFilesChecks)))
            return;
        var pair = LocalWalkChecks.Pair(root) with
        {
            Id = Guid.NewGuid().ToString("N")
        };
        CloudFiles.Register(pair);
        try
        {
            int fetches = 0;
            var connection = CloudFiles.CfConnectSyncRoot(root, (request, _, _, offset, length) =>
            {
                Interlocked.Increment(ref fetches);
                CloudFiles.CfExecute(request, offset, length, null);
            }, _ => { }, new Loop.RepairChecks.Log());
            try
            {
                var parent = Directory.CreateDirectory(Path.Combine(root, "selected")).FullName;
                using (var handle = LocalNative.Open(parent,
                    LocalNative.MarkAccess | LocalNative.ReadAttributes, FileShare.ReadWrite))
                    CloudFiles.CfConvertToPlaceholder(handle, null, dehydrate: false);
                Check.Require(File.GetAttributes(parent).HasFlag(FileAttributes.ReparsePoint),
                    "Missing cloud directory tag");
                var path = Path.Combine(parent, "file");
                var bytes = System.Text.Encoding.UTF8.GetBytes(argument);
                await File.WriteAllBytesAsync(path, bytes);
                using var hash = new ContentHash();
                hash.Append(bytes);
                var version = ("rev", hash.Finish(), hash.TotalBytes);
                using (var handle = LocalNative.Open(path,
                    LocalNative.ReadData | LocalNative.WriteData, FileShare.ReadWrite))
                {
                    CloudFiles.CfConvertToPlaceholder(handle, version, dehydrate: false);
                    CloudFiles.CfSetPinState(handle, PinState.Pinned);
                }
                Check.Require(File.GetAttributes(path)
                    .HasFlag(FileAttributes.ReparsePoint | LocalFacts.Pinned),
                    "Missing pinned cloud file");
                await Accept(path);
                CloudFiles.CfCreatePlaceholders(parent, "cold", version, DateTimeOffset.UtcNow);
                await Reject(Path.Combine(parent, "cold"));
                Check.Require(Volatile.Read(ref fetches) == 0,
                    "Route input recalled a cloud-only file");
            }
            finally
            {
                CloudFiles.CfDisconnectSyncRoot(connection);
            }
        }
        finally
        {
            CloudFiles.Unregister(pair.Id);
        }
    }

    // A file that another program has open: the user reads its path, or the name it gets in Dropbox when it is known only by an address. The outcome
    // keeps what was picked, which Retry needs. Notices an address in the sentence, and another sentence for a path.
    private static async Task NamedUploads(DropboxProvider provider, Commands commands, string account, string folder)
    {
        var inUse = new WriteResult(Outcome.Permanent, null, nameof(TextKey.FailLocalInUse), null);
        await using var picking = new HostContractChecks.Fixture(_ => provider, accountFiles: provider,
            wrapLocal: files => new PickedFiles(files), writer: new OneRefusal(inUse));
        await picking.Start();
        var api = new HostApi(picking.Host, commands);
        var path = Path.Combine(folder, "Report.txt");
        foreach (var (source, shown) in new[] { (path, path), ("content://example/7", "Report.txt") })
        {
            var outcomes = new List<ItemOutcome>();
            await api.Call("item.upload", new ItemUpload(account, [new(source, "To/Report.txt")]), default, row =>
                { outcomes.Add(row.Deserialize<ItemOutcome>(ApiWire.Json)!); return Task.CompletedTask; });
            Check.Require(outcomes is [{ Status: ApiResult.Failed, Destination: "To/Report.txt" } row] && row.Path == source
                && row.Reason == Text.Get(TextKey.FailLocalInUse, (TextArg.Path, shown)),
                "A refused upload said: " + string.Join(" | ", outcomes));
        }
    }

    // A device that knows one small file under every address and path.
    private sealed class PickedFiles(ILocalFiles files) : TestDoubles.PortableNames(files), ISelectedFiles
    {
        string? ISelectedFiles.Source(string given) => given;
        Task<(LocalFacts Facts, LocalReadStream? Body)?> ISelectedFiles.Read(string source, CancellationToken ct) =>
            Task.FromResult<(LocalFacts Facts, LocalReadStream? Body)?>((new(false, 1, 1, DateTime.UnixEpoch.Ticks), new(new MemoryStream([1]))));
        IDisposable? ISelectedFiles.Hold(string folder, LocalFacts? expected) => null;
        LocalFacts ISelectedFiles.CreateChild(string directory, string name) => throw new NotSupportedException();
        void ISelectedFiles.RenameChild(string directory, string oldName, string name, LocalFacts expected) => throw new NotSupportedException();
        Task<string> ISelectedFiles.Export(string directory, string name, Func<FileStream, Task> fill, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class OneRefusal(WriteResult refusal) : IRemoteWriter
    {
        public int UploadBatchMaximum => 1;
        public Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<WriteResult>>([.. items.Select(_ => refusal)]);
        public Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> remotePaths, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class StopsWhenRead(string json, CancellationTokenSource stop) : StringContent(json)
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) stop.Cancel();
        }
    }

    private sealed class FullDisk
    {
        // winerror.h ERROR_DISK_FULL as an HRESULT, raised while the answer is written to the file.
        public string Value => throw new IOException(null, unchecked((int)0x80070070));
    }

    // After a write Dropbox has done its part and only then the export stops: the user reads why and not to repeat it. A read is only cancelled.
    private static async Task LateExport(HostApi api, string account, List<string> calls,
        Action<CancellationTokenSource> stopAfterReply)
    {
        using var pc = new Convergence.PcUser();
        var folder = Directory.CreateDirectory(pc.At("out")).FullName;
        var output = Path.Combine(folder, "answer.json");
        using var stop = new CancellationTokenSource();
        stopAfterReply(stop);
        calls.Clear();
        var cancelled = await api.Call("dropbox.api", new DropboxCall(account, DropboxProtocol.Delete,
            false, """{"path":"id:chosen","parent_rev":"selected"}""", Out: output), stop.Token);
        var warning = Text.Get(TextKey.DropboxExportFailed, (TextArg.Message, ""));
        Check.Require(stop.IsCancellationRequested && cancelled.Status == ApiResult.Failed
            && cancelled.ShownReason() is { } shown && shown.Length > warning.Length
            && shown.StartsWith(warning, StringComparison.Ordinal)
            && calls.SequenceEqual([DropboxProtocol.Delete])
            && !Directory.EnumerateFileSystemEntries(folder).Any(),
            $"A late cancel answered {cancelled.Status} {cancelled.ShownReason()} after {string.Join(' ', calls)}");

        using var stopRead = new CancellationTokenSource();
        stopAfterReply(stopRead);
        calls.Clear();
        ApiResult? read = null;
        try
        {
            read = await api.Call("dropbox.api", new DropboxCall(account, DropboxProtocol.TemporaryLink,
                true, Out: output), stopRead.Token);
        }
        catch (OperationCanceledException) when (stopRead.IsCancellationRequested) { }
        Check.Require(read == null && calls.SequenceEqual([DropboxProtocol.TemporaryLink])
            && !Directory.EnumerateFileSystemEntries(folder).Any(),
            $"A cancelled read answered {read?.Status} {read?.ShownReason()} after {string.Join(' ', calls)}");

        var sent = 0;
        try
        {
            await Core.Act.AccountActions.RouteFiles("{}", null, output, false, (_, _, _, _) =>
            {
                sent++;
                return Task.FromResult<(Outcome Outcome, object? Value)>((Outcome.Done, new FullDisk()));
            }, default);
            throw new InvalidDataException("An export onto a full disk succeeded");
        }
        catch (ItemFailedException e)
        {
            Check.Require(e.Cause == TextKey.DropboxExportFailed
                && e.Message == warning + Text.Get(TextKey.FailLocalNoSpace) && sent == 1
                && !Directory.EnumerateFileSystemEntries(folder).Any(),
                $"A full disk after the answer read {e.Message} after {sent} calls");
        }
    }

    // The upload that found Dropbox full is due again by itself and then goes through; nothing asks for a Repair.
    private static async Task FullDropbox()
    {
        using var pc = new Convergence.PcUser();
        var (pair, cloud) = await Loop.RepairChecks.Bound(pc);
        var clock = new FakeTimeProvider();
        await using var db = await Core.Store.Db.OpenAsync(pc.At("full.db"), default, clock);
        await db.Pairs.AddAsync(pair, default);
        var path = Path.Combine(pair.LocalRoot, "file");
        await File.WriteAllTextAsync(path, "content");
        await db.Observed.ApplyLocalAsync(pair.Id, [new("file", LocalStat.Read(path))], null, default);
        ItemRow Row() => db.Pairs.Find(pair.Id, PathNames.Key("file"))!;
        IReadOnlyList<ItemRow> Due() =>
            Core.Store.DueBatch.Read(db, pair.Id, db.NowMs, int.MaxValue, default).Batch.Rows;

        var full = true;
        var writer = new Act.ActorChecks.Provider
        {
            Upload = async item => full
                ? new(Outcome.Permanent, null, nameof(TextKey.FailDropboxNoSpace), null)
                : (await cloud.UploadAsync([item], default)).Single()
        };
        var relisted = 0;
        var actor = new Core.Act.Actor(pair, () => new(pair, DriveType.Fixed), db.Observed, db.Base,
            Convergence.PcUser.Device(), cloud, writer, SettingsParser.Load(), new Loop.RepairChecks.Log(),
            clock, () => relisted++);
        await actor.RunAsync([new(Op.Upload, Row())], true, default);
        Check.Require(relisted == 0, "A full Dropbox made the pair list everything again");
        var retry = await db.Observed.NextDueAsync(pair.Id, default);
        Check.Require(Row() is { Base: null, LastError: nameof(TextKey.FailDropboxNoSpace) }
            && retry > db.NowMs && Due().Count == 0,
            "An upload into a full Dropbox was not kept for a later try");

        full = false;
        using var timer = clock.CreateTimer(_ => { }, null,
            DateTimeOffset.FromUnixTimeMilliseconds(retry!.Value) - clock.GetUtcNow(),
            Timeout.InfiniteTimeSpan);
        clock.AdvanceToNextTimer();
        Check.Require(Due().Any(row => row.Key == Row().Key), "The waiting upload did not come due by itself");
        await actor.RunAsync([new(Op.Upload, Row())], true, default);
        Check.Require(Row() is { Base: not null, LastError: null },
            "The waiting upload did not go through once there was space");
        Check.Require(!Text.Get(TextKey.FailDropboxNoSpace).Contains(Text.Get(TextKey.HumanTitleRepair),
            StringComparison.OrdinalIgnoreCase), "The text for a full Dropbox sends the user to a Repair");
    }

    // A drive deletes only an empty folder, and the deletion can wait behind another change that puts the first file in it.
    private static async Task FolderFilledWhileWaiting()
    {
        var failures = new List<string>();
        foreach (var (drive, filled) in new[] { (true, true), (true, false), (false, true) })
        {
            var ahead = new TaskCompletionSource<HttpResponseMessage>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            int sent = 0, listed = 0, metadata = 0;
            bool created = false, early = false;
            var other = filled ? "/Parent/Folder/Child" : "/Parent/Other";
            async Task<HttpResponseMessage> Create()
            {
                var reply = await ahead.Task;
                created = true;
                return reply;
            }
            using var http = new HttpClient(new ReplyWire((request, _) =>
            {
                var route = Routes.NameOf(request.RequestUri);
                if (route == DropboxProtocol.CreateFolder)
                    return Create();
                if (route == DropboxProtocol.Delete)
                    sent++;
                if (route == DropboxProtocol.GetMetadata)
                    metadata++;
                if (route == DropboxProtocol.ListFolder)
                {
                    listed++;
                    early |= !created;
                }
                // The first page may be empty although more follows.
                return Json(route switch
                {
                    DropboxProtocol.GetMetadata =>
                        """{".tag":"folder","id":"id:folder","path_display":"/Parent/Folder"}""",
                    DropboxProtocol.ListFolder => filled
                        ? """{"entries":[],"cursor":"more","has_more":true}"""
                        : """{"entries":[],"cursor":"end","has_more":false}""",
                    // The child is there only once its creation has ended.
                    DropboxProtocol.ListFolderContinue => created
                        ? """{"entries":[{".tag":"folder","id":"id:child","path_display":"/Parent/Folder/Child"}],"cursor":"end","has_more":false}"""
                        : """{"entries":[],"cursor":"end","has_more":false}""",
                    DropboxProtocol.Delete =>
                        """{"metadata":{".tag":"folder","id":"id:folder","path_display":"/Parent/Folder"}}""",
                    _ => throw new InvalidOperationException(route)
                });
            }));
            var (fixture, provider, api, _, account) = await HostContractChecks.OverWire(http, writes: true);
            await using var host = fixture;
            var rows = new List<ItemOutcome>();
            // The account is open now, so the deletion asks all it asks before its wait at once.
            Check.Require((await api.Call("item.stat", new ItemStat(account, Id: "id:folder"))).IsOk(),
                "The folder was not found");
            var metadataBefore = metadata;
            var change = provider.CreateFoldersAsync([other], default);
            var deletion = api.Call(ApiWire.CallFrame("item.delete",
                new ItemDelete(account, [new("Parent/Folder", "id:folder")], drive), api.instance),
                default, row => { rows.Add((ItemOutcome)row!); return Task.CompletedTask; });
            Check.Require(!change.IsCompleted && !deletion.IsCompleted,
                "The deletion did not wait behind the other change");
            if (metadata != metadataBefore)
                failures.Add($"drive {drive}, filled {filled}: looked up the folder before the change ahead ended");
            ahead.SetResult(await Json(
                $$$"""{"metadata":{".tag":"folder","id":"id:child","path_display":"{{{other}}}"}}"""));
            if (await change.WaitAsync(Check.HangLimit) is not [{ Outcome: Outcome.Done }])
                failures.Add($"drive {drive}, filled {filled}: the change ahead failed");
            await deletion.WaitAsync(Check.HangLimit);
            if (early || listed != (drive ? 1 : 0))
                failures.Add($"drive {drive}, filled {filled}: listed {listed} times, "
                    + (early ? "before" : "after") + " the change ahead ended");
            var keeps = drive && filled;
            var lookedUp = metadata - metadataBefore;
            if (sent != (keeps ? 0 : 1) || lookedUp != 1 || rows is not [{ Path: "Parent/Folder" } row]
                || row.IsOk() == keeps
                || row.Reason != (keeps ? Text.Get(TextKey.InfoFolderKept) : null))
                failures.Add($"drive {drive}, filled {filled}: {sent} deletions sent, {lookedUp} look-ups, "
                    + string.Join(" | ", rows));
        }
        Check.Require(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    // Another device can move a folder for as long as the question stands, and a deletion by its ID would follow it there.
    private static async Task MovedWhileAsked()
    {
        // Each item as the question named it and where its ID is now: null is not found, "" is outside the account, "deleted" keeps the shown path.
        (string Shown, string? Now, bool File)[] items = [];
        var calls = new List<(bool Look, bool Done, string Shown)>();
        using var http = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            var route = Routes.NameOf(request.RequestUri);
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var answers = (route == DropboxProtocol.DeleteBatch ? doc.RootElement.GetProperty("entries").EnumerateArray().ToArray() : new[] { doc.RootElement }).Select(entry =>
            {
                var id = entry.GetProperty("path").GetString()!;
                var (shown, now, file) = items[int.Parse(id[3..], System.Globalization.CultureInfo.InvariantCulture)];
                // A file goes only in the version that was shown, and a move gives it a new one.
                var refusal = now == null ? "not_found" : now != "/" + shown && entry.TryGetProperty("parent_rev", out _) ? "incorrect_rev" : null;
                calls.Add((route == DropboxProtocol.GetMetadata, refusal == null, shown));
                return (Refused: refusal != null, Body: refusal != null
                    ? $$$"""{".tag":"path","path":{".tag":"{{{refusal}}}"}}"""
                    : now == "deleted" && route == DropboxProtocol.GetMetadata
                        ? $$$"""{".tag":"deleted","path_display":"/{{{shown}}}"}"""
                        : $$$"""{".tag":"{{{(file ? "file" : "folder")}}}","id":"{{{id}}}","path_display":{{{(now == "" ? "null" : $"\"{now}\"")}}}}""");
            }).ToArray();
            if (route == DropboxProtocol.DeleteBatch)
                return await Json($$$"""{".tag":"complete","entries":[{{{string.Join(',', answers.Select(a => a.Refused
                    ? $$$"""{".tag":"failure","failure":{{{a.Body}}}}""" : $$$"""{".tag":"success","metadata":{{{a.Body}}}}"""))}}}]}""");
            var (refused, body) = answers.Single();
            return refused
                ? new(System.Net.HttpStatusCode.Conflict) { Content = new StringContent($$$"""{"error":{{{body}}}}""") }
                : await Json(route == DropboxProtocol.GetMetadata ? body : $$$"""{"metadata":{{{body}}}}""");
        }));
        var (fixture, _, api, _, account) = await HostContractChecks.OverWire(http, writes: true);
        await using var host = fixture;
        var failures = new List<string>();
        foreach (var selection in new (string Shown, string? Now, bool File)[][] {
            [("Parent/Folder", "/Parent/Folder", false)], [("Parent/Folder", "/parent/FOLDER", false)], [("Parent/Folder", "/Other/Folder", false)],
            [("Parent/Folder", "/Other/Parent/Folder", false)], [("Parent/Folder", null, false)], [("Parent/Folder", "deleted", false)],
            [("File", "/File", true)], [("File", "/Other/File", true)],
            [("A", "/A", true), ("B", "/Other/B", true), ("C", "/C", true)], [("A", "/A", false), ("B", "/B", false), ("C", "/C", true)],
            [("A", "/A", false), ("B", "/Other/B", false), ("C", "", false), ("D", "/D", false), ("E", "/E", true)] })
        {
            items = selection;
            calls.Clear();
            ItemOutcome[] rows = [];
            await api.Call("item.delete", new ItemDelete(account, [.. items.Select((x, i) => new LiveItem(x.Shown, $"id:{i}", x.File ? "shown" : null))]),
                default, row => Task.FromResult(rows = [.. rows, row.Deserialize<ItemOutcome>(ApiWire.Json)!]));
            var deleted = calls.Where(x => !x.Look && x.Done).Select(x => x.Shown).Order().ToArray();
            var stay = items.Where(x => !PathNames.Same("/" + x.Shown, x.Now)).ToArray();
            if (!deleted.SequenceEqual(items.Except(stay).Select(x => x.Shown)) || calls.Count(x => x.Look) > items.Count(x => !x.File)
                || !rows.Select(x => x.Path).Order().SequenceEqual(items.Select(x => x.Shown)) || rows.Count(x => x.IsOk()) != deleted.Length
                || stay.Any(x => x.Now != "" && rows.Single(r => r.Path == x.Shown).Reason != Text.Get(TextKey.FilesItemChanged, (TextArg.Path, x.Shown))))
                failures.Add($"{string.Join(", ", items)}: {string.Join(' ', calls)}, {string.Join(" | ", rows)}");
        }
        Check.Require(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    internal static async Task Run()
    {
        await FolderCreateReplies();
        await DeleteNeedsVersion();
        await FullDropbox();
        await MovedWhileAsked();
        CancellationTokenSource? stopAfterReply = null;
        await FolderFilledWhileWaiting();
        var calls = new List<string>();
        (System.Net.HttpStatusCode Status, string Body) refusal = (default, "");
        string? relocationRefusal = null;
        using var http = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            var route = Routes.NameOf(request.RequestUri)!;
            calls.Add(route);
            if (route == "files/get_thumbnail_v2")
            {
                var response = await Json("image");
                response.Headers.Add("Dropbox-API-Result", """{"content_hash":"source"}""");
                return response;
            }
            if (route == DropboxProtocol.Upload)
            {
                var content = await request.Content!.ReadAsStringAsync(ct);
                var argument = request.Headers.GetValues(DropboxProtocol.ArgHeader).Single();
                return await Json(JsonSerializer.Serialize(new
                {
                    content,
                    argument
                }));
            }
            if (route == "files/upload_session/append_batch")
            {
                using var sent = JsonDocument.Parse(
                    request.Headers.GetValues(DropboxProtocol.ArgHeader).Single());
                return await Json(JsonSerializer.Serialize(new
                {
                    received = sent.RootElement.GetProperty("entries").GetArrayLength()
                }));
            }
            if (route == DropboxProtocol.Download)
                return new(refusal.Status) { Content = new StringContent(refusal.Body) };
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var arg = doc.RootElement;
            if (route == "files/upload_session/start_batch")
                return await Json("""{"session_ids":[]}""");
            if (route == DropboxProtocol.GetMetadata)
            {
                var id = arg.GetProperty("path").GetString();
                if (id == "/Refused")
                    return await Json("""{".tag":"file","id":"id:refused","path_display":"/Refused","rev":"first","size":1,"content_hash":"hash","server_modified":"2000-01-01T00:00:00Z","client_modified":"2000-01-01T00:00:00Z"}""");
                if (id == "id:gone")
                    return new(System.Net.HttpStatusCode.Conflict)
                    {
                        Content =
                            new StringContent("""{"error":{".tag":"path","path":{".tag":"not_found"}}}""")
                    };
                Check.Require(id is "id:folder" or "id:file",
                    "Destination was not looked up by ID");
                return await Json(JsonSerializer.Serialize(
                    new Dictionary<string, string> { { ".tag", id == "id:folder" ? "folder"
                    : "file" }, { "id", id! }, { "path_display", "/Current" } }));
            }
            if (route == DropboxProtocol.Delete)
            {
                Check.Require(arg.GetProperty("path").GetString() == "id:chosen"
                    && arg.GetProperty("parent_rev").GetString() == "selected",
                    "Delete addressed a replacement");
                const string removed = """{"metadata":{"id":"id:chosen","path_display":"/Moved"}}""";
                if (Interlocked.Exchange(ref stopAfterReply, null) is { } stop)
                    return new(System.Net.HttpStatusCode.OK) { Content = new StopsWhenRead(removed, stop) };
                return await Json(removed);
            }
            if (route == DropboxProtocol.Copy || route == DropboxProtocol.Move)
            {
                Check.Require(arg.GetProperty("from_path").GetString() == "id:chosen"
                    && !arg.GetProperty("autorename").GetBoolean(),
                    "Relocation lost source identity or allowed overwrite");
                var target = arg.GetProperty("to_path").GetString()!;
                Check.Require(calls[^2] == DropboxProtocol.GetMetadata ? target == "/Current/Leaf"
                    : target.StartsWith("ns:42/", StringComparison.Ordinal),
                    "Relocation missed the selected parent");
                if (relocationRefusal != null)
                    return new(System.Net.HttpStatusCode.Conflict)
                    {
                        Content = new StringContent(relocationRefusal)
                    };
                return await Json(JsonSerializer.Serialize(new
                {
                    metadata = new Dictionary<string, string> { { ".tag", "folder" },
                        { "id", route == DropboxProtocol.Copy ? "id:new" : "id:chosen" },
                        { "path_display", target.StartsWith("ns:", StringComparison.Ordinal)
                        ? target[5..] : target } }
                }));
            }
            if (route == DropboxProtocol.TemporaryLink)
            {
                const string link = """{"link":"https://example.invalid/video"}""";
                if (Interlocked.Exchange(ref stopAfterReply, null) is { } stop)
                    return new(System.Net.HttpStatusCode.OK) { Content = new StopsWhenRead(link, stop) };
                return await Json(link);
            }
            if (route == DropboxProtocol.ListLinks)
                return await Json("""{"links":[{"url":"https://example.invalid/item"}],"has_more":false}""");
            if (route == DropboxProtocol.ListRevisions && arg.GetProperty("path").GetString() == "/None")
                return await Json("""{"is_deleted":true,"has_more":false,"entries":[]}""");
            if (route == DropboxProtocol.ListRevisions)
                return await Json("""{"is_deleted":false,"has_more":true,"entries":[{"rev":"r","server_modified":"2000-01-01T00:00:00Z","size":1}]}""");
            throw new InvalidOperationException(route);
        }));
        var (fixture, provider, api, commands, account) = await HostContractChecks.OverWire(http);
        await using var host = fixture;
        var productRoot = fixture.Folder.FullName;
        await using (var limited = new HostContractChecks.Fixture(_ => provider))
        {
            await limited.Start();
            var readOnly = new HostApi(limited.Host, commands);
            Check.Require((await readOnly.Call("dropbox.api",
                new DropboxCall(account, DropboxProtocol.GetMetadata,
                true))).Status == ApiResult.Unsupported,
                "raw route fell back to reader");
            var unsupported = await readOnly.Call("item.revisions",
                new ItemRevisions(account, "File"));
            Check.Require(unsupported.Status == ApiResult.Failed
                && unsupported.Reason?.StartsWith(nameof(InvalidCastException),
                StringComparison.Ordinal) == true &&
                calls.Count == 0, "The reader supplied an undeclared account capability");
        }
        // A device that cannot act on picked files says so before anything is asked of Dropbox.
        await using (var portless = new HostContractChecks.Fixture(_ => provider, accountFiles: provider,
            wrapLocal: files => new TestDoubles.PortableNames(files)))
        {
            await portless.Start();
            var without = new HostApi(portless.Host, commands);
            foreach (var (method, input) in new (string, object)[] {
                ("item.download", new ItemDownload(account, [new("File", null)], productRoot)),
                ("item.upload", new ItemUpload(account, [new(productRoot, "Folder")])) })
            {
                var answer = await without.Call(method, input, default, _ => Task.CompletedTask);
                Check.Require(answer.Status == ApiResult.Unsupported && calls.Count == 0,
                    $"{method} without picked files answered {answer.Status} after {calls.Count} calls");
            }
        }
        await NamedUploads(provider, commands, account, productRoot);
        await RouteFiles(api, account, fixture, calls);
        await RouteInputs(api, account, fixture.Folder, calls);
        await LateExport(api, account, calls, stop => stopAfterReply = stop);
        calls.Clear();
        var outcomes = new List<ItemOutcome>();
        Task<ApiResult> Move(string parent, string id, string leaf, bool copy = false) =>
            api.Call("item.move", new ItemMove(account,
            [new(new("File", "id:chosen"), new(parent, id), leaf)], copy), default, row =>
            { outcomes.Add(row.Deserialize<ItemOutcome>(
            ApiWire.Json)!); return Task.CompletedTask; });
        Check.Require((await Move("", "ns:43", "Leaf")).Status == ApiResult.Partial
            && calls.Count == 0, "Unbound root admitted a mutation");
        outcomes.Clear();
        Check.Require((await Move("Stale", "id:gone", "Leaf")).Status == ApiResult.Partial
            && (await Move("Stale", "id:file", "Leaf")).Status == ApiResult.Partial &&
            outcomes.Count == 2 && outcomes.All(o =>
                o.Status == ApiResult.Failed && o.Reason == Text.Get(
                TextKey.FilesDestinationUnbound)) &&
            calls.SequenceEqual(new[] { DropboxProtocol.GetMetadata, DropboxProtocol.GetMetadata }),
                "Missing or non-folder parent admitted a mutation");
        Check.Require((await Move("Stale", "id:folder", "Leaf")).IsOk()
            && (await Move("Stale", "id:folder", "Leaf", true)).IsOk(),
            "Nested move or copy missed the resolved path");
        var moved = await Move("", "ns:42", "file");
        var copied = await Move("", "ns:42", "Copy", true);
        var deleted = await provider.DeleteAsync([new("/File", "selected", "id:chosen")], default);
        Check.Require(Routes.PolicyOf(DropboxProtocol.TemporaryLink) == Routes.Policy.Read
            && await provider.VideoLink("/File", default) == "https://example.invalid/video",
            "Video preview must use a read route");
        var link = await provider.Link("/File", default);
        var history = await provider.Revisions("/File", default);
        var refused = await provider.Restore("/File", null, default);
        Check.Require(moved.IsOk() && copied.IsOk() && deleted.Single().Outcome == Outcome.Done
            && link.Link != null && history.More && !history.IsDeleted
            && history.Items.Single().Size == 1
            && refused is { Outcome: Outcome.Permanent, Error: nameof(TextKey.FilesRestoreLive) } &&
            calls.SequenceEqual(new[] { DropboxProtocol.GetMetadata, DropboxProtocol.GetMetadata,
                DropboxProtocol.GetMetadata, DropboxProtocol.Move, DropboxProtocol.GetMetadata,
                DropboxProtocol.Copy, DropboxProtocol.Move, DropboxProtocol.Move,
                DropboxProtocol.Copy, DropboxProtocol.Delete, DropboxProtocol.TemporaryLink,
                DropboxProtocol.ListLinks, DropboxProtocol.ListRevisions,
                DropboxProtocol.ListRevisions }),
                "Unexpected account effects, live restore or shared-link creation");
        // The second item would land inside itself: nothing is sent for it and the first result stands.
        outcomes.Clear();
        var mixed = await api.Call("item.move", new ItemMove(account,
            [new(new("File", "id:chosen"), new("", "ns:42"), "Kept"),
            new(new("Current", "id:other"), new("Stale", "id:folder"), "Leaf")]), default, row =>
            { outcomes.Add(row.Deserialize<ItemOutcome>(ApiWire.Json)!); return Task.CompletedTask; });
        Check.Require(mixed.Status == ApiResult.Partial && outcomes.Count == 2 && outcomes[0].IsOk()
            && outcomes[1] is { Path: "Current", Status: ApiResult.Failed,
                Reason: "You can't move or copy an item to itself or inside itself." }
            && calls.TakeLast(3).SequenceEqual(new[] { DropboxProtocol.ListRevisions,
                DropboxProtocol.Move, DropboxProtocol.GetMetadata }),
            "A move that was not sent did not count as failed beside the one that was done");
        // A request that is refused as a whole says why, and nothing is sent for it.
        calls.Clear();
        foreach (var (parent, leaf, key) in new[] {
            ("id:chosen", "Leaf", TextKey.FilesIntoItself),
            ("id:folder", "a/b", TextKey.FilesMoveIncomplete),
            ("", "Leaf", TextKey.FilesMoveIncomplete) })
        {
            var whole = await Move("Stale", parent, leaf);
            Check.Require(whole.Status == ApiResult.Invalid && whole.Refusal == key && calls.Count == 0,
                $"A move of an item to '{parent}' as '{leaf}' answered {whole}");
        }
        foreach (var (method, input) in new (string, object)[] {
            ("item.download", new ItemDownload(account, [new("File", null)], "relative")),
            ("item.delete", new ItemDelete(account, [new("File", "")])),
            ("item.restore", new ItemRestore(account, [])),
            ("item.link", new ItemLink(account, [])),
            ("item.upload", new ItemUpload(account, [new("relative", "File")])) })
        {
            var whole = await api.Call(method, input, default, _ => Task.CompletedTask);
            Check.Require(whole is { Status: ApiResult.Invalid, Refusal: TextKey.FilesMoveIncomplete }
                && calls.Count == 0, $"An incomplete {method} answered {whole}");
        }
        // Only a taken name is called taken. A taken or refused name is the one at the destination.
        foreach (var (body, said) in new[] {
            ("""{"error":{".tag":"to","to":{".tag":"conflict","conflict":{".tag":"file"}}}}""",
                "Current/Leaf is already taken by a different item."),
            ("""{"error":{".tag":"to","to":{".tag":"disallowed_name"}}}""",
                "Dropbox does not allow the name Current/Leaf. Rename the item before retrying."),
            ("""{"error":{".tag":"from_lookup","from_lookup":{".tag":"not_found"}}}""",
                "File has changed, moved or been removed in Dropbox.") })
        {
            relocationRefusal = body;
            outcomes.Clear();
            await Move("Stale", "id:folder", "Leaf");
            Check.Require(outcomes is [{ Path: "File", Status: ApiResult.Failed } row] && row.Reason == said,
                "A refused move said: " + string.Join(" | ", outcomes));
        }
        relocationRefusal = null;
        // Both refusals of a restore reach the user in their own words, and nothing is restored.
        outcomes.Clear();
        calls.Clear();
        await api.Call("item.restore", new ItemRestore(account, [new("File", null),
            new("None", null)]), default, row =>
            { outcomes.Add(row.Deserialize<ItemOutcome>(ApiWire.Json)!); return Task.CompletedTask; });
        Check.Require(outcomes.All(o => o.Status == ApiResult.Failed)
            && outcomes.Select(o => o.Reason).SequenceEqual([
                "This file isn't deleted. Open Version History to restore a specific version.",
                "No saved file version is available. For folders, check Deleted files on dropbox.com."])
            && calls.SequenceEqual([DropboxProtocol.ListRevisions, DropboxProtocol.ListRevisions]),
            "A refused restore: " + string.Join(" | ", outcomes.Select(o => o.Reason)));
        // A single file that Dropbox does not give out: the user reads our words, the log keeps the request.
        using var log = LogFiles.OpenApp(productRoot);
        var failures = new List<string>();
        foreach (var (status, body, reason) in new[] {
            (System.Net.HttpStatusCode.Conflict,
                """{"error_summary":"path/restricted_content/..","error":{".tag":"path","path":{".tag":"restricted_content"}}}""",
                "path/restricted_content/.."),
            (System.Net.HttpStatusCode.BadRequest, "request body: path: did not match pattern",
                "request body: path: did not match pattern"),
            (System.Net.HttpStatusCode.BadRequest, "123", "123"),
            (System.Net.HttpStatusCode.Conflict,
                """{"error_summary":"other/unlisted/..","error":{".tag":"other"}}""",
                "other/unlisted/..") })
        {
            refusal = (status, body);
            outcomes.Clear();
            await api.Call("item.download", new ItemDownload(account, [new("Refused", null)],
                productRoot), default, row =>
                { outcomes.Add(row.Deserialize<ItemOutcome>(ApiWire.Json)!); return Task.CompletedTask; });
            var cause = Text.Get(TextKey.ProviderFailure, (TextArg.Name, DropboxProtocol.Download),
                (TextArg.Count, ((int)status).ToString(
                    System.Globalization.CultureInfo.InvariantCulture)), (TextArg.Message, reason));
            if (calls.Last() != DropboxProtocol.Download
                || outcomes is not [{ Status: ApiResult.Failed } outcome]
                || outcome.Reason != Text.Get(TextKey.RequestFailed)
                || RunLogChecks.ProcessLines(productRoot).Count(line =>
                    line.Contains(cause, StringComparison.Ordinal)) != 1)
                failures.Add(reason + ": " + string.Join(" | ", outcomes.Select(o => o.Reason)));
        }
        Check.Require(failures.Count == 0, "A refused download was not shown in our words or not "
            + "logged once with its cause: " + string.Join(Environment.NewLine, failures));
    }

    // A folder made by hand says why Dropbox refuses its name, and keeps its other replies.
    private static async Task FolderCreateReplies()
    {
        var cloud = new FakeDropbox(TimeProvider.System);
        var writer = new AccountWriter(cloud, path => path switch {
            "/Elsewhere/Refused" => new WriteResult(Outcome.Permanent, null, nameof(TextKey.FailDropboxNameRejected), null),
            "/Elsewhere/Cancelled" => WriteResult.Cancelled,
            "/Elsewhere/Unknown" => new WriteResult(Outcome.Lost, null, "lost", null),
            _ => null });
        await using var f = new HostContractChecks.Fixture(_ => cloud, cloud: cloud, writer: writer);
        await f.Start();
        var (api, _, account) = f.Connected(f.Commands.Api);
        cloud.User.CreateFolder("/Elsewhere");
        cloud.User.Create("/Elsewhere/Taken", [1]);
        var created = await api.Call("folder.create", new CreateFolder(account, "/Elsewhere", "Child"));
        var refused = await api.Call("folder.create", new CreateFolder(account, "/Elsewhere", "Refused"));
        var taken = await api.Call("folder.create", new CreateFolder(account, "/Elsewhere", "Taken"));
        var cancelled = await api.Call("folder.create", new CreateFolder(account, "/Elsewhere", "Cancelled"));
        var unknown = await api.Call("folder.create", new CreateFolder(account, "/Elsewhere", "Unknown"));
        var invalid = await api.Call("folder.create", new CreateFolder(account, "/Elsewhere", "../Bad"));
        Check.Require(created.IsOk() && ((JsonElement)created.Value!).GetString() == "/Elsewhere/Child"
            && (await cloud.ReadOneAsync("/Elsewhere/Child", default)).Facts is { IsFolder: true },
            $"A new folder answered {created}");
        Check.Require(refused is { Status: ApiResult.Failed, Refusal: null }
            && refused.Reason == Text.Get(TextKey.FailDropboxNameRejected, (TextArg.Path, "/Elsewhere/Refused"))
            && (await cloud.ReadOneAsync("/Elsewhere/Refused", default)).Facts == null,
            $"A name Dropbox refuses answered {refused}");
        Check.Require(taken is { Status: ApiResult.Conflict, Refusal: null }
            && taken.Reason == Text.Get(TextKey.ClashNameTaken, (TextArg.Path, "/Elsewhere/Taken")),
            $"A taken name answered {taken}");
        Check.Require(cancelled is { Status: ApiResult.Cancelled, Reason: null },
            $"A cancelled create answered {cancelled}");
        Check.Require(unknown is { Status: ApiResult.Unknown, Reason: "lost", Refusal: TextKey.RequestFailed },
            $"An unknown create answered {unknown}");
        Check.Require(invalid.Status == ApiResult.Invalid, $"An invalid child name answered {invalid}");
    }

    private sealed class AccountWriter(FakeDropbox cloud, Func<string, WriteResult?>? special = null) : IRemoteWriter
    {
        internal int Deletes;
        public int UploadBatchMaximum => cloud.UploadBatchMaximum;
        public Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> remotePaths, CancellationToken ct) =>
            remotePaths.Count == 1 && special?.Invoke(remotePaths[0]) is { } answer
                ? Task.FromResult<IReadOnlyList<WriteResult>>([answer])
                : cloud.CreateFoldersAsync(remotePaths, ct);
        public Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items, CancellationToken ct) => cloud.UploadAsync(items, ct);
        public Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items, CancellationToken ct) => cloud.MoveAsync(items, ct);
        public async Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items, CancellationToken ct)
        {
            var results = await cloud.DeleteAsync(items, ct);
            Deletes += results.Count(result => result.Outcome == Outcome.Done);
            return results;
        }
    }

    // A file in Dropbox goes only in the version that was seen; a folder goes without one.
    private static async Task DeleteNeedsVersion()
    {
        var cloud = new FakeDropbox(TimeProvider.System);
        var reader = new Loop.PairLoopChecks.Reader(cloud);
        var writer = new AccountWriter(cloud);
        await using var f = new HostContractChecks.Fixture(_ => reader, cloud: cloud, writer: writer, accountFiles: new HomeSpace(deleteMaximum: 3));
        await f.Start();
        using var app = LogFiles.OpenApp(f.Folder.FullName);
        var (api, _, account) = f.Connected(f.Commands.Api);
        var rows = new List<ItemOutcome>();
        long Lookups() => reader.Calls[nameof(IRemoteReader.ReadOneAsync)];
        var failures = new List<string>();
        void Verify(bool ok, string message)
        {
            if (!ok) failures.Add(message);
        }
        Task<ApiResult> Delete(params LiveItem[] items) {
            rows.Clear();
            return api.Call("item.delete", new ItemDelete(account, items), default, row => {
                rows.Add(row.Deserialize<ItemOutcome>(ApiWire.Json)!);
                return Task.CompletedTask;
            });
        }
        // A file without its version, with a newer copy there: nothing is deleted and the row names what is missing.
        var file = cloud.User.Create("/File.txt", [1]);
        var newer = cloud.User.Edit("/File.txt", [1, 2]);
        var before = writer.Deletes;
        var unversioned = await Delete(new LiveItem("File.txt", file.Id));
        Verify(unversioned.Status == ApiResult.Partial && rows is [{ Path: "File.txt", Status: ApiResult.Failed } missingRow]
            && missingRow.Reason == "File.txt was not deleted because its version is missing."
            && writer.Deletes == before && (await cloud.ReadOneAsync("/File.txt", default)).Facts?.Rev == newer.Rev,
            $"A file without its version answered {unversioned}: {string.Join(" | ", rows)}");
        // A file with its version goes as before and needs no look-up.
        var versioned = cloud.User.Create("/Versioned.txt", [1]);
        var lookupsBefore = Lookups();
        before = writer.Deletes;
        var withVersion = await Delete(new LiveItem("Versioned.txt", versioned.Id, versioned.Rev));
        Verify(withVersion.IsOk() && rows is [{ Path: "Versioned.txt", Status: ApiResult.Ok }]
            && writer.Deletes == before + 1 && Lookups() == lookupsBefore
            && (await cloud.ReadOneAsync("/Versioned.txt", default)).Facts == null,
            $"A file with its version answered {withVersion}: {string.Join(" | ", rows)}");
        // A folder without a version is looked up by ID and deleted as before.
        var folder = cloud.User.CreateFolder("/Folder");
        cloud.User.Create("/Folder/Child.txt", [1]);
        before = writer.Deletes;
        lookupsBefore = Lookups();
        var bareFolder = await Delete(new LiveItem("Folder", folder.Id));
        Verify(bareFolder.IsOk() && rows is [{ Path: "Folder", Status: ApiResult.Ok }]
            && writer.Deletes == before + 1 && Lookups() == lookupsBefore + 1
            && (await cloud.ReadOneAsync("/Folder", default)).Facts == null,
            $"A folder without a version answered {bareFolder}: {string.Join(" | ", rows)}");
        // A mixed list answers the rows with a version first and the refused row last.
        var mixVersioned = cloud.User.Create("/Mix/A.txt", [1]);
        var mixFolder = cloud.User.CreateFolder("/Mix/Folder");
        var mixBare = cloud.User.Create("/Mix/Old.txt", [1]);
        before = writer.Deletes;
        lookupsBefore = Lookups();
        var mixed = await Delete(new LiveItem("Mix/A.txt", mixVersioned.Id, mixVersioned.Rev),
            new LiveItem("Mix/Folder", mixFolder.Id), new LiveItem("Mix/Old.txt", mixBare.Id));
        Verify(mixed.Status == ApiResult.Partial && rows.Count == 3
            && rows[0] is { Path: "Mix/A.txt", Status: ApiResult.Ok }
            && rows[1] is { Path: "Mix/Folder", Status: ApiResult.Ok }
            && rows[2] is { Path: "Mix/Old.txt", Status: ApiResult.Failed } refusedRow
            && refusedRow.Reason == "Mix/Old.txt was not deleted because its version is missing."
            && writer.Deletes == before + 2 && Lookups() == lookupsBefore + 2
            && (await cloud.ReadOneAsync("/Mix/A.txt", default)).Facts == null
            && (await cloud.ReadOneAsync("/Mix/Folder", default)).Facts == null
            && (await cloud.ReadOneAsync("/Mix/Old.txt", default)).Facts != null,
            $"A mixed list answered {mixed}: {string.Join(" | ", rows)}");
        // An item gone meanwhile is not sent and says it went meanwhile.
        var gone = cloud.User.Create("/Gone.txt", [1]);
        cloud.User.Delete("/Gone.txt");
        before = writer.Deletes;
        lookupsBefore = Lookups();
        var absent = await Delete(new LiveItem("Gone.txt", gone.Id));
        Verify(absent.Status == ApiResult.Partial && rows is [{ Path: "Gone.txt", Status: ApiResult.Failed } goneRow]
            && goneRow.Reason == Text.Get(TextKey.FilesItemChanged, (TextArg.Path, "Gone.txt"))
            && writer.Deletes == before && Lookups() == lookupsBefore + 1,
            $"A gone item answered {absent}: {string.Join(" | ", rows)}");
        // A failed look-up deletes nothing and reports the failure on the row.
        var failed = cloud.User.Create("/Fails.txt", [1]);
        cloud.Faults.Add(new(nameof(IRemoteReader.ReadOneAsync), 0, 1, FaultKind.CursorReset));
        before = writer.Deletes;
        lookupsBefore = Lookups();
        var unread = await Delete(new LiveItem("Fails.txt", failed.Id));
        Verify(unread.Status == ApiResult.Partial && rows is [{ Path: "Fails.txt", Status: ApiResult.Failed } failedRow]
            && !string.IsNullOrEmpty(failedRow.Reason) && writer.Deletes == before
            && Lookups() == lookupsBefore + 1
            && (await cloud.ReadOneAsync("/Fails.txt", default)).Facts != null,
            $"A failed look-up answered {unread}: {string.Join(" | ", rows)}");
        // A full group followed by a bad path deletes nothing, as when all paths are checked first.
        var groupA = cloud.User.Create("/Group/A.txt", [1]);
        var groupB = cloud.User.Create("/Group/B.txt", [1]);
        var groupC = cloud.User.Create("/Group/C.txt", [1]);
        before = writer.Deletes;
        var bad = await Delete(new LiveItem("Group/A.txt", groupA.Id, groupA.Rev),
            new LiveItem("Group/B.txt", groupB.Id, groupB.Rev),
            new LiveItem("Group/C.txt", groupC.Id, groupC.Rev),
            new LiveItem("Group/Bad//Path.txt", "id:bad"));
        Verify(bad is { Status: ApiResult.Invalid, Refusal: TextKey.InvalidInventoryPath }
            && writer.Deletes == before
            && (await cloud.ReadOneAsync("/Group/A.txt", default)).Facts != null
            && (await cloud.ReadOneAsync("/Group/B.txt", default)).Facts != null
            && (await cloud.ReadOneAsync("/Group/C.txt", default)).Facts != null,
            $"A full group with a later bad path answered {bad} and deleted {writer.Deletes - before} items");
        // A client that goes at the first row after a group settled leaves every settled row in the log.
        var closedA = cloud.User.Create("/Closed/A.txt", [1]);
        var closedB = cloud.User.Create("/Closed/B.txt", [1]);
        rows.Clear();
        var broken = await api.Call("item.delete", new ItemDelete(account,
            [new("Closed/A.txt", closedA.Id, closedA.Rev), new("Closed/B.txt", closedB.Id, closedB.Rev)]), default, row => {
                rows.Add(row.Deserialize<ItemOutcome>(ApiWire.Json)!);
                if (rows.Count == 1) throw new IOException("client gone");
                return Task.CompletedTask;
            });
        var logged = RunLogChecks.ProcessLines(f.Folder.FullName);
        Verify(broken.Status == ApiResult.Failed
            && logged.Any(line => line.Contains("\tItemDelete\tClosed/A.txt\t", StringComparison.Ordinal) && line.EndsWith("\tok", StringComparison.Ordinal))
            && logged.Any(line => line.Contains("\tItemDelete\tClosed/B.txt\t", StringComparison.Ordinal) && line.EndsWith("\tok", StringComparison.Ordinal))
            && (await cloud.ReadOneAsync("/Closed/A.txt", default)).Facts == null
            && (await cloud.ReadOneAsync("/Closed/B.txt", default)).Facts == null,
            $"A client that went after one settled row left the log with: {string.Join(" | ", logged)}");
        Check.Require(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
