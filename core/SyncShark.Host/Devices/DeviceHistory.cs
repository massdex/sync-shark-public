using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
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
        // Another device's files in progress are not known.
        if (request.Action == ActivityRead.Progress && !Dropbox.Connections.IsGoogle(request.Account))
            return ActivityLiveRows.ReadProgress(request, [], host.Settings.StoragePageSize, string.Empty, string.Empty, ct);
        return await HeldAsync(request.Account, request.Device, (device, stop) => PageAsync(request, device, stop), ct);
    }

    /// <summary>Lists the downloaded logs of one pair that have a line since the time asked, the one with the newest line first. It is never whole while something of that pair and time is not here.</summary>
    internal Task<ApiResult> Runs(RunList request, CancellationToken ct) => HeldAsync(request.Account, request.Device, async (device, stop) =>
    {
        var logs = device.LogsOf(request.Pair);
        await LatestAsync(device, logs, stop); // Every log has its time then.
        var rows = logs.Where(log => log.Held.Count != 0 && !(log.Latest < request.Since))
            .Select(log => (Key: RunReader.NewestFirst(log.Latest?.UtcDateTime ?? default, log.Shown), Row: new RunInfo(log.Shown, default, false)))
            .Where(row => string.CompareOrdinal(row.Key, request.After) > 0).OrderBy(row => row.Key, StringComparer.Ordinal);
        return Whole(await ReplyPage.Fill(rows.ToAsyncEnumerable(), stop), device, request.Since?.ToUnixTimeSeconds() ?? long.MinValue, logs);
    }, ct);

    /// <summary>Reads the lines of one downloaded log. An ID from before its lines moved finds none; what of the log is not here, the list of logs tells.</summary>
    internal Task<ApiResult> Lines(RunLines request, CancellationToken ct) => HeldAsync(request.Account, request.Device, (device, stop) =>
        device.Find(request.Pair, request.Log) is { } held
            ? ReaderOf(device).Lines(request with { Log = held.Run }, stop) : Task.FromResult(new ApiResult(ApiResult.Missing)), ct);

    // Every read of what was downloaded: it has the device alone, and its answer ends with the account's connection.
    private async Task<ApiResult> HeldAsync(string? account, string? id, Func<DeviceDownloads, CancellationToken, Task<ApiResult>> read, CancellationToken ct)
    {
        if (Dropbox.Connections.IsGoogle(account)) return new(ApiResult.Absent, Refusal: TextKey.AccountMissing);
        if (string.IsNullOrEmpty(account)) return new(ApiResult.Invalid, Refusal: TextKey.DeviceAccountRequired);
        if (id == null || !ResourceNames.IsId(id)) return new(ApiResult.Invalid);
        var device = devices.GetValueOrDefault((account, id)) ?? new(account, id);
        return await WhileConnected(device, stop => device.Alone(async () =>
        {
            if (device.Described is { Record.IsNewer: true }) return new(ApiResult.Refused, Refusal: TextKey.DeviceFormatNewer);
            var result = await read(device, stop);
            stop.ThrowIfCancellationRequested();
            return result;
        }, stop), ct);
    }

    private static ApiResult Whole(ApiResult result, DeviceDownloads device, long since, IEnumerable<DeviceDownloads.Log> logs) =>
        result.Status is ApiResult.Ok or ApiResult.Partial && device.Problem(since, logs) is { } problem ? result with { Status = ApiResult.Partial, Refusal = problem } : result;

    private RunReader ReaderOf(DeviceDownloads device) => new(host, files, store.Folder(device.Account, device.Id));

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

    // Without an answer the device is offline; Dropbox can ask to come back later; anything else that fails leaves a part unread.
    private static TextKey Problem(Exception error)
    {
        LogFiles.Report(nameof(DeviceHistory), error);
        return error switch
        {
            HttpRequestException { StatusCode: null } or HttpIOException => TextKey.DeviceHistoryOffline,
            RefusedReadException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } => TextKey.OutcomeBusy,
            _ => TextKey.DeviceHistoryIncomplete
        };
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
        if (listed.Rev == device.Described?.Listed.Rev) return false;
        await using var content = store.Stage();
        await folder.DownloadAsync(DevicePaths.Record(device.Id), listed, content, ct);
        var record = await DeviceRecord.ReadAsync(content, ct);
        await device.Alone(() => Task.FromResult(device.Described = new(listed, record)), ct);
        return true;
    }

    // The present state of one follow and its only sender. A change only wakes it, and a message is made when it is sent, so one at most waits. A window that is gone ends the listening first.
    private async Task<ApiResult> FollowAsync(DeviceFollow request, DeviceDownloads device, Func<object?, Task> progress, CancellationToken ct)
    {
        var changed = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        var slot = new PairActivitySlot(() => changed.Writer.TryWrite(true));
        var since = Seconds(request.Since);
        var news = await device.Alone(async () =>
        {
            await LatestAsync(device, device.Logs, ct);
            return Snapshot(true, device.Problem(since, device.Logs));
        }, ct);
        if (news.History != 0 || device.Described != null) changed.Writer.TryWrite(true);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var listening = ListenAsync(request, device, slot, Tell, stop.Token);
        DeviceActivity? sent = null;
        _ = listening.ContinueWith(_ => changed.Writer.Complete(), TaskScheduler.Default);
        try
        {
            await foreach (var signal in changed.Reader.ReadAllAsync(ct))
            {
                DeviceActivity frame;
                lock (slot)
                {
                    changed.Reader.TryRead(out _);
                    frame = slot.Wait is { Kind: PairActivityKind.WaitForDropbox } busy
                        ? news with { Busy = true, RetryAtUtc = busy.RetryAtUtc } : news;
                }
                if (frame != sent) await progress(Fitting(frame));
                sent = frame;
            }
        }
        finally
        {
            await stop.CancelAsync();
            await ((Task)listening).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        return await listening;

        DeviceActivity Snapshot(bool reading, TextKey? why) => new(device.Info(why), device.Logs.Max(log => log.Latest),
            device.Described?.Record.Report, device.Described?.Reported, reading, History: device.History);
        Task<bool> Tell(bool reading, TextKey? why, bool sample)
        {
            lock (slot)
            {
                news = sample ? Snapshot(reading, why) : news with { Reading = reading };
                return Task.FromResult(changed.Writer.TryWrite(true));
            }
        }
    }

    // One job in over 40 lines: the place reached, the request still under way and what the last reading missed decide together whether to read on, wait or end.
    private async Task<ApiResult> ListenAsync(DeviceFollow request, DeviceDownloads device, PairActivitySlot slot, Func<bool, TextKey?, bool, Task<bool>> tell, CancellationToken ct)
    {
        var since = Seconds(request.Since);
        ActivityFolder? folder = null;
        string? place = null;
        var asked = request.Ask ? AskAsync(device) : null;
        while (true)
        {
            bool heard = false, arrived = false, empty = false;
            TextKey? missing = null, known = null;
            try
            {
                PairActivitySlot.Current.Value = slot;
                if (place != null)
                {
                    try { if (!await folder!.ChangedAsync(place, host.Settings.Clock, ct)) continue; }
                    catch (Exception e) when (e is ListingCursorResetException or FileNotFoundException) { place = null; }
                }
                folder ??= await OpenAsync(request.Account, ct);
                (place, heard, arrived) = await BringAsync(folder, device, place, since, sample => tell(true, null, sample), ct);
            }
            catch (RefusedReadException e) when (place != null && e.Reply.Wait is { } wait && wait > TimeSpan.Zero)
            {
                if (e.StatusCode == System.Net.HttpStatusCode.TooManyRequests) slot.Wait = new(PairActivityKind.WaitForDropbox);
                try { await ClockWait.WaitAsync(wait, host.Settings.Clock, ct); }
                finally { slot.Wait = null; }
                continue;
            }
            catch (Exception e) when (e is not (OutOfMemoryException or KeyNotFoundException) && !ct.IsCancellationRequested)
            {
                place = null;
                var problem = Problem(e);
                await device.Alone(() => Task.FromResult(device.Unlisted = problem), ct);
            }
            finally
            {
                PairActivitySlot.Current.Value = null;
                if (asked?.IsCompletedSuccessfully == true) known = (await asked)?.Refusal;
                if ((heard || place == null) && !ct.IsCancellationRequested) await device.Alone(async () =>
                {
                    await LatestAsync(device, device.Logs, ct);
                    missing = device.Problem(since, device.Logs);
                    empty = device.Empty;
                    return (place != null || !empty) && await tell(false, missing ?? known, true);
                }, ct);
            }
            if (place == null || missing == TextKey.DeviceFormatNewer) return new(empty ? ApiResult.Failed : ApiResult.Partial, Refusal: missing);
            if (!heard) continue;
            var failure = asked == null ? null : await asked.WaitAsync(ct);
            if (request.Once) return missing != null ? new(empty ? ApiResult.Failed : ApiResult.Partial, Refusal: missing) : failure ?? ApiResult.Success;
            if (failure == null && arrived) failure = await AskAsync(device).WaitAsync(ct);
            if (failure != null && known == null && missing == null)
                await device.Alone(() => tell(false, failure.Refusal, true), ct);
            asked = null;
        }
    }

    // One message holds it whole: notices go from the end until it does, and without room for the pairs themselves the report goes. The totals stay.
    private static DeviceActivity Fitting(DeviceActivity news)
    {
        if (news.Report is not { } report) return news;
        var over = ApiWire.Frame(PipeFrame.Output, news).Length - sizeof(byte) - PipeFrame.MaximumPayload;
        if (over <= 0) return news;
        return DeviceRecord.Trimmed(report, over, ApiWire.Json) is { } trimmed ? news with { Report = trimmed } : news with { Report = null, ChangedAt = null };
    }

    // One group: without a place everything in the folder, else what changed since then. Gives the place to go on from, or none when the folder went away.
    private async Task<(string? Place, bool Heard, bool Arrived)> BringAsync(ActivityFolder folder, DeviceDownloads device, string? place, long since, Func<bool, Task<bool>> reported, CancellationToken ct)
    {
        var path = DevicePaths.Folder(device.Id);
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
            if (place != null && heard) await reported(false);
            await device.Alone(() => Task.FromResult(device.Unlisted = whole ? null : TextKey.DeviceHistoryIncomplete), ct);
            return (whole ? last!.Cursor : null, true, whole && await FetchAsync(folder, device, since, reported, ct));
        }
        finally { device.Bringing.Release(); }
    }

    // A damaged record leaves the previous names in use. A new report does not wait for the pieces. A missing piece does not stop the rest of the group.
    private async Task<bool> FetchAsync(ActivityFolder folder, DeviceDownloads device, long since, Func<bool, Task<bool>> reported, CancellationToken ct)
    {
        var arrived = false;
        try { if (device.Record is { } record) arrived = await RecordAsync(folder, device, record, ct); }
        catch (Exception e) when (e is not OutOfMemoryException && !ct.IsCancellationRequested) { Problem(e); }
        if (device.Described is { Record.IsNewer: true }) return arrived;
        if (arrived) await device.Alone(() => reported(true), ct);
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
    private async Task LatestAsync(DeviceDownloads device, IEnumerable<DeviceDownloads.Log> logs, CancellationToken ct)
    {
        foreach (var log in logs.Where(log => log.Held.Count != 0 && log.Latest == null))
        {
            var path = PathOf(device, log);
            await foreach (var line in files.Backward(path, files.Length(path), host.Settings.LogReadBufferBytes, ct))
            {
                if (!RunEvent.TryParseStored(line.Text, out var at, out _)) continue;
                log.Latest = at;
                break;
            }
        }
    }

    // Whoever asks while a request to the device is under way gets the end of that one.
    private Task<ApiResult?> AskAsync(DeviceDownloads device)
    {
        lock (device)
            return device.Asking is { IsCompleted: false } asking ? asking : device.Asking = RequestAsync(device);
    }

    // Tells the device that somebody looks: a new version of the one request file that this device writes to it. Once begun, only the end of the account's connection ends it.
    private async Task<ApiResult?> RequestAsync(DeviceDownloads device)
    {
        var ct = device.Dropped;
        var path = DevicePaths.Request(device.Id, store.DeviceId());
        try
        {
            var folder = await OpenAsync(device.Account, ct);
            Task<WriteResult> Write() => folder.WriteAsync(path, Encoding.UTF8.GetBytes(ResourceNames.NewId()), host.Settings.Clock.GetUtcNow(), device.Request, ct);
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
        var reader = ReaderOf(device);
        var names = device.Names();
        var marks = request.Positions?.OfType<HistoryPosition>().Select(mark => (mark.Pair, mark.Log)).ToHashSet();
        if (device.Empty && request.Pair is { } asked) names.TryAdd(asked, asked); // Its pairs are not known yet.
        var pairs = names.Select(pair => new PairDef(pair.Key, pair.Value, string.Empty, string.Empty, string.Empty, device.Account, new([], []), null, null))
            .Where(pair => ActivityReader.Selected(request, pair)).Select(pair => new PairInfo(pair, false, null, null, null)).ToArray();
        // A bookmark names a log by its shown ID, so one from before its lines moved finds no log, and the client opens the selection again.
        // A log that came since joins then too: added to a bookmark it would count as one that this device still writes.
        var result = await ActivityReader.ReadPage(request, pairs,
            (list, _) => device.LogsOf(list.Pair).Where(log => log.Held.Count != 0 && marks?.Contains((log.Pair, log.Shown)) != false)
                .Select(log => (log.Shown, new RunInfo(log.Shown, default, false))).ToAsyncEnumerable(),
            (lines, token, previous) => device.Find(lines.Pair, lines.Log) is { } log
                ? reader.Lines(lines with { Log = log.Run }, token, previous) : Task.FromResult(new ApiResult(ApiResult.Missing)),
            host.Settings.StoragePageSize, record?.Device ?? string.Empty, record?.Bin ?? string.Empty, _ => Task.CompletedTask, ct);
        return Whole(result, device, Seconds(request.Query.Span?.Start.UtcDateTime ?? request.Query.Since), device.Logs);
    }

    // Dropbox keeps the time of a piece in whole seconds.
    private static long Seconds(DateTime since) => new DateTimeOffset(since.ToUniversalTime()).ToUnixTimeSeconds();
}
