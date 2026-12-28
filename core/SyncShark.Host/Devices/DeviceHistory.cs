using System.Collections.Concurrent;
using System.Text;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Host.Presentation;

namespace SyncShark.Host;

/// <summary>Lists the other devices of an account, brings what they have sent to this one and reads it for Activity. What is downloaded is only shown.
/// In Dropbox it writes nothing but this device's requests.</summary>
// One type: listing, following, reading and forgetting share the devices known since the start and the one store behind them.
internal sealed class DeviceHistory
{
    private readonly Host host;
    private readonly Commands commands;
    private readonly AccountBrowser browser;
    private readonly DeviceStore store;
    private readonly LogFiles files = new();
    private readonly ConcurrentDictionary<(string Account, string Id), DeviceDownloads> devices = new();

    /// <summary>Starts with an empty store: what an earlier start downloaded is not known any more.</summary>
    internal DeviceHistory(Host host, Commands commands, AccountBrowser browser)
    {
        (this.host, this.commands, this.browser) = (host, commands, browser);
        // The product folder of this host is the one that holds its logs. A host that is not attached has none, and nothing to clear.
        store = host.Sender?.Store ?? new(Path.GetDirectoryName(host.Logs) ?? commands.ProductRoot);
        if (host.Logs != null) Clear(null);
    }

    /// <summary>The devices that have sent something to one account, or to any connected one. An account that cannot be reached gives those known since the start.</summary>
    internal async Task<ApiResult> List(DeviceList request, CancellationToken ct)
    {
        IReadOnlyList<string> accounts = request.Account is { } one ? [one] : commands.Connections.Read(commands.ProductRoot);
        List<DeviceInfo> rows = [];
        TextKey? problem = null;
        foreach (var account in accounts)
        {
            if (Dropbox.Connections.IsGoogle(account)) continue;
            var list = await ListAsync(account, ct);
            rows.AddRange(list.Devices);
            problem ??= list.Problem;
        }
        return new(problem == null ? ApiResult.Ok : ApiResult.Partial, rows.ToArray(), Refusal: problem);
    }

    /// <summary>Brings a device's activity since a time and reports each arrival, until the call ends or the folder cannot be followed any more.</summary>
    internal async Task<ApiResult> Follow(DeviceFollow request, Func<object?, Task> progress, CancellationToken ct)
    {
        if (Dropbox.Connections.IsGoogle(request.Account)) return new(ApiResult.Absent, Refusal: TextKey.AccountMissing);
        if (!ResourceNames.IsId(request.Device) || request.Device == store.DeviceId()) return new(ApiResult.Invalid);
        if (request.Ask) LogFiles.Result(nameof(DeviceFollow), LogFiles.Requested, detail: request.Device);
        var device = devices.GetOrAdd((request.Account, request.Device), key => new(key.Account, key.Id));
        return await WhileConnected(device, stop => FollowAsync(request, device, progress, stop), ct);
    }

    /// <summary>Reads one Activity window over what was downloaded of a device; an empty one while nothing is here. It is never whole while something of its period is not here.</summary>
    internal async Task<ApiResult> Read(ActivityRequest request, CancellationToken ct)
    {
        if (Dropbox.Connections.IsGoogle(request.Account)) return new(ApiResult.Absent, Refusal: TextKey.AccountMissing);
        // Another device's files in progress are not known.
        if (request.Action == ActivityRead.Progress) return ActivityReader.ReadProgress(request, [], host.Settings.StoragePageSize, string.Empty, string.Empty, ct);
        if (string.IsNullOrEmpty(request.Account)) return new(ApiResult.Invalid, Refusal: TextKey.DeviceAccountRequired);
        if (!ResourceNames.IsId(request.Device!)) return new(ApiResult.Invalid);
        var device = devices.GetValueOrDefault((request.Account, request.Device!)) ?? new(request.Account, request.Device!);
        return await WhileConnected(device, stop => device.Alone(() => PageAsync(request, device, stop), stop), ct);
    }

    /// <summary>Drops everything of an account, and ends the calls that still bring or read it.</summary>
    internal async Task ForgetAsync(string account)
    {
        foreach (var (key, _) in devices)
            if (key.Account == account && devices.TryRemove(key, out var removed)) await removed.DropAsync();
        Clear(account);
    }

    private void Clear(string? account)
    {
        try { store.Clear(account); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LogFiles.Report(nameof(DeviceHistory), e); }
    }

    private static async Task<ApiResult> WhileConnected(DeviceDownloads device, Func<CancellationToken, Task<ApiResult>> call, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, device.Dropped);
        try { return await call(stop.Token); }
        catch (OperationCanceledException) when (device.Dropped.IsCancellationRequested && !ct.IsCancellationRequested) { return new(ApiResult.Absent, Refusal: TextKey.AccountMissing); }
    }

    // Each call has its own, because one instance follows one folder at a time.
    private async Task<ActivityFolder> OpenAsync(string account, CancellationToken ct) => new((await browser.Provider(account, ct)).Files!.ForHome());

    // Without an answer the device is offline; anything else that fails leaves a part unread.
    private static TextKey Problem(Exception error)
    {
        LogFiles.Report(nameof(DeviceHistory), error);
        return error is HttpRequestException { StatusCode: null } or HttpIOException ? TextKey.DeviceHistoryOffline : TextKey.DeviceHistoryIncomplete;
    }

    private async Task<(List<DeviceInfo> Devices, TextKey? Problem)> ListAsync(string account, CancellationToken ct)
    {
        try
        {
            var folder = await OpenAsync(account, ct);
            List<DeviceInfo> rows = [];
            var last = default(RemotePage);
            await foreach (var page in folder.ListAsync(DevicePaths.Root, retry: false, ct))
            {
                last = page;
                var found = page.Entries.Where(entry => entry.Facts is { IsFolder: true }).Select(entry => PathNames.Name(entry.Path))
                    .Where(name => ResourceNames.IsId(name) && name != store.DeviceId());
                foreach (var group in found.Chunk(Environment.ProcessorCount))
                    rows.AddRange(await Task.WhenAll(group.Select(id => DescribeAsync(folder, devices.GetOrAdd((account, id), key => new(key.Account, key.Id)), ct))));
            }
            return (rows, last is { HasMore: true } ? TextKey.DeviceHistoryIncomplete : null);
        }
        catch (Exception e) when (e is not (OutOfMemoryException or KeyNotFoundException) && !ct.IsCancellationRequested)
        {
            return ([.. devices.Where(known => known.Key.Account == account && known.Value.Described != null).Select(known => known.Value.Info(null))], Problem(e));
        }
    }

    private async Task<DeviceInfo> DescribeAsync(ActivityFolder folder, DeviceDownloads device, CancellationToken ct)
    {
        if (!device.Bringing.Wait(TimeSpan.Zero, ct)) return device.Info(null);
        try
        {
            var listed = await folder.FindAsync(DevicePaths.Record(device.Id), ct);
            if (listed == null) return device.Info(TextKey.DeviceHistoryIncomplete);
            await RecordAsync(folder, device, listed, ct);
            return device.Info(null);
        }
        catch (Exception e) when (e is not OutOfMemoryException && !ct.IsCancellationRequested) { return device.Info(Problem(e)); }
        finally { device.Bringing.Release(); }
    }

    private async Task<bool> RecordAsync(ActivityFolder folder, DeviceDownloads device, RemoteFacts listed, CancellationToken ct)
    {
        if (listed.Rev == device.Described?.Rev) return false;
        await using var content = store.Stage();
        await folder.DownloadAsync(DevicePaths.Record(device.Id), listed, content, ct);
        var record = await DeviceRecord.ReadAsync(content, ct);
        await device.Alone(() => Task.FromResult(device.Described = new(listed.Rev!, record)), ct);
        return true;
    }

    // One device follow owns the cursor, request task and progress reports until it returns or stops, so separate owners would have to pass that same progress state back and forth.
    private async Task<ApiResult> FollowAsync(DeviceFollow request, DeviceDownloads device, Func<object?, Task> progress, CancellationToken ct)
    {
        var since = Seconds(request.Since);
        var folder = default(ActivityFolder);
        var place = default(string);
        var asked = Task.FromResult<ApiResult?>(null);
        try
        {
            while (true)
            {
                bool heard = true, arrived = false;
                try
                {
                    if (folder == null)
                    {
                        folder = await OpenAsync(request.Account, ct);
                        if (request.Ask) asked = AskAsync(folder, device, ct); // What was sent before does not wait for it.
                    }
                    (place, heard, arrived) = await BringAsync(folder, device, place, since, ct);
                    if (!heard) continue;
                }
                catch (RefusedReadException e) when (place != null && e.Reply.Wait is { } wait && wait > TimeSpan.Zero)
                { await ClockWait.WaitAsync(wait, host.Settings.Clock, ct); continue; }
                catch (Exception e) when (e is not (OutOfMemoryException or KeyNotFoundException) && !ct.IsCancellationRequested)
                {
                    place = null;
                    var problem = Problem(e);
                    await device.Alone(() => Task.FromResult(device.Unlisted = problem), ct);
                }
                var (now, empty) = await device.Alone(async () => (new DeviceActivity(device.Info(device.Problem(since)), await LatestAsync(device, ct)), device.Empty), ct);
                // Also when nothing is new or here yet: the page waits for the first report. A list that failed with nothing here is told by the end of the call.
                // A cached report consumes the page's request unless it tells the page that the request failed.
                if (place == null && !empty && !request.Once && now.Device.Problem != TextKey.DeviceFormatNewer &&
                    (folder == null && request.Ask || await asked != null))
                    await progress(now with { Device = now.Device with { Problem = TextKey.RequestFailed } });
                else if (!(place == null && empty)) await progress(now);
                if (place == null || now.Device.Problem == TextKey.DeviceFormatNewer)
                    return new(empty ? ApiResult.Failed : ApiResult.Partial, Refusal: now.Device.Problem);
                var failure = await asked;
                if (request.Once) return failure ?? new(now.Device.Problem == null ? ApiResult.Ok : empty ? ApiResult.Failed : ApiResult.Partial, Refusal: now.Device.Problem);
                if (failure == null && arrived) failure = await AskAsync(folder!, device, ct);
                if (failure != null)
                {
                    await progress(now with { Device = now.Device with { Problem = failure.Refusal } });
                    asked = Task.FromResult<ApiResult?>(null);
                }
            }
        }
        finally { await asked; }
    }

    // One group: without a place everything in the folder, else what changed since then. Gives the place to go on from, or none when the folder went away.
    private async Task<(string? Place, bool Heard, bool Arrived)> BringAsync(ActivityFolder folder, DeviceDownloads device, string? place, long since, CancellationToken ct)
    {
        var path = DevicePaths.Folder(device.Id);
        if (place != null)
        {
            try { if (!await folder.ChangedAsync(place, host.Settings.Clock, ct)) return (place, false, false); }
            catch (Exception e) when (e is ListingCursorResetException or FileNotFoundException) { place = null; }
        }
        // Only the held connection is outside the order of this device. No network call holds the page lock.
        await device.Bringing.WaitAsync(ct);
        try
        {
            RemotePage? last = null;
            bool heard = false;
            async Task Take(IAsyncEnumerable<RemotePage> pages)
            {
                await foreach (var page in pages)
                {
                    heard |= await device.Alone(() => Task.FromResult(device.Note(page.Entries, place == null && last == null)), ct);
                    last = page;
                }
            }
            if (place != null)
            {
                try { await Take(folder.Changes(place, ct)); }
                catch (Exception e) when (e is ListingCursorResetException or FileNotFoundException) { place = null; last = null; }
            }
            if (place == null) await Take(folder.ListAsync(path, retry: false, ct));
            var whole = last is { HasMore: false };
            if (whole && !heard) return (last!.Cursor, false, false);
            await device.Alone(() => Task.FromResult(device.Unlisted = whole ? null : TextKey.DeviceHistoryIncomplete), ct);
            return (whole ? last!.Cursor : null, true, whole && await FetchAsync(folder, device, since, ct));
        }
        finally { device.Bringing.Release(); }
    }

    // A damaged record leaves the previous names in use. A missing piece does not stop the rest of the group.
    private async Task<bool> FetchAsync(ActivityFolder folder, DeviceDownloads device, long since, CancellationToken ct)
    {
        var arrived = false;
        try { if (device.Record is { } record) arrived = await RecordAsync(folder, device, record, ct); }
        catch (Exception e) when (e is not OutOfMemoryException && !ct.IsCancellationRequested) { Problem(e); }
        if (device.Described is { Record.IsNewer: true }) return arrived;
        try
        {
            // Select each bounded group before its joins can change what is missing.
            foreach (var group in device.Logs.SelectMany(Pieces).Chunk(Environment.ProcessorCount))
                await group.Aggregate(Task.CompletedTask, (turn, piece) => piece(turn));

            IEnumerable<Func<Task, Task>> Pieces(DeviceDownloads.Log log)
            {
                int index = 0;
                long offset = 0;
                foreach (var (number, facts) in log.Missing(since)) yield return turn => PieceAsync(number, facts, turn);

                async Task PieceAsync(int number, RemoteFacts listed, Task previous)
                {
                    try
                    {
                        await using var lines = store.Stage();
                        await using (var content = store.Stage())
                        {
                            await folder.DownloadAsync(DevicePaths.Piece(device.Id, log.Pair, log.Run, number), listed, content, ct);
                            await ActivityPieces.UnpackAsync(content, lines, ct);
                        }
                        await previous;
                        await device.Alone(async () =>
                        {
                            var file = new FileInfo(PathOf(device, log));
                            var range = log.Range(number, file, ref index, ref offset);
                            await log.JoinAsync(store, device, number, listed.Rev!, file.Name, range, lines, ct);
                            return arrived = true;
                        }, ct);
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested && e is InvalidDataException or ItemFailedException or FileNotFoundException) { Problem(e); }
                    finally { await previous; } // A failed download cannot let later pieces overtake earlier ones.
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException && !ct.IsCancellationRequested) { Problem(e); }
        return arrived;
    }

    private string PathOf(DeviceDownloads device, DeviceDownloads.Log log) => files.Resolve(store.Folder(device.Account, device.Id), log.Pair, log.Run)!;

    // The caller has the device alone.
    private async Task<DateTimeOffset?> LatestAsync(DeviceDownloads device, CancellationToken ct)
    {
        foreach (var log in device.Logs.Where(log => log.Held.Count != 0 && log.Latest == null))
        {
            var path = PathOf(device, log);
            await foreach (var line in files.Backward(path, files.Length(path), host.Settings.LogReadBufferBytes, ct))
            {
                if (!RunEvent.TryParseStored(line.Text, out var at, out _)) continue;
                log.Latest = at;
                break;
            }
        }
        return device.Logs.Max(log => log.Latest);
    }

    // Tells the device that somebody looks: a new version of the one request file that this device writes to it.
    private async Task<ApiResult?> AskAsync(ActivityFolder folder, DeviceDownloads device, CancellationToken ct)
    {
        var path = DevicePaths.Request(device.Id, store.DeviceId());
        Task<WriteResult> Write() => folder.WriteAsync(path, Encoding.UTF8.GetBytes(ResourceNames.NewId()), host.Settings.Clock.GetUtcNow(), device.Request, ct);
        try
        {
            var result = await Write();
            if (result.Outcome == Outcome.Changed)
            {
                // An earlier start left one, or somebody deleted it.
                device.Request = (await folder.FindAsync(path, ct))?.Rev;
                result = await Write();
            }
            LogFiles.Result(nameof(DeviceFollow), result.Outcome.ToString(), path, result.Error ?? string.Empty);
            if (result.Outcome != Outcome.Done) return new(ApiResult.Partial, Reason: result.Error, Refusal: TextKey.RequestFailed);
            device.Request = result.Facts!.Rev;
            return null;
        }
        catch (Exception e) when (e is not OutOfMemoryException && !ct.IsCancellationRequested)
        {
            LogFiles.Report(nameof(DeviceFollow), e);
            return new(ApiResult.Partial, Reason: RunLog.FailureTag(e), Refusal: TextKey.RequestFailed);
        }
    }

    // The caller has the device alone.
    private async Task<ApiResult> PageAsync(ActivityRequest request, DeviceDownloads device, CancellationToken ct)
    {
        var record = device.Described?.Record;
        if (record is { IsNewer: true }) return new(ApiResult.Refused, Refusal: TextKey.DeviceFormatNewer);
        var reader = new RunReader(host, files, store.Folder(device.Account, device.Id));
        var names = device.Names();
        var marks = request.Positions?.OfType<HistoryPosition>().Select(mark => (mark.Pair, mark.Log)).ToHashSet();
        var shown = device.Logs.Where(log => log.Held.Count != 0)
            .ToDictionary(log => (log.Pair, log.Shown));
        var byPair = shown.Values.Where(log => marks?.Contains((log.Pair, log.Shown)) != false).ToLookup(log => log.Pair);
        if (device.Empty && request.Pair is { } asked) names.TryAdd(asked, asked); // Its pairs are not known yet.
        var pairs = names.Select(pair => new PairDef(pair.Key, pair.Value, string.Empty, string.Empty, string.Empty, device.Account, new([], []), null, null))
            .Where(pair => ActivityReader.Selected(request, pair)).Select(pair => new PairInfo(pair, false, null, null, null)).ToArray();
        // A bookmark names a log by its shown ID, so one from before its lines moved finds no log, and the client opens the selection again.
        // A log that came since joins then too: added to a bookmark it would count as one that this device still writes.
        var result = await ActivityReader.ReadPage(request, pairs,
            (list, _) => byPair[list.Pair].Select(log => (log.Shown, new RunInfo(log.Shown, default, false))).ToAsyncEnumerable(),
            (lines, token, previous) => shown.TryGetValue((lines.Pair, lines.Log), out var log)
                ? reader.Lines(lines with { Log = log.Run }, token, previous) : Task.FromResult(new ApiResult(ApiResult.Missing)),
            host.Settings.StoragePageSize, record?.Device ?? string.Empty, record?.Bin ?? string.Empty, _ => Task.CompletedTask, ct);
        ct.ThrowIfCancellationRequested();
        return result.Status is ApiResult.Ok or ApiResult.Partial && device.Problem(Seconds(request.Query.Span?.Start.UtcDateTime ?? request.Query.Since)) is { } problem
            ? result with { Status = ApiResult.Partial, Refusal = problem } : result;
    }

    // Dropbox keeps the time of a piece in whole seconds.
    private static long Seconds(DateTime since) => new DateTimeOffset(since.ToUniversalTime()).ToUnixTimeSeconds();
}
