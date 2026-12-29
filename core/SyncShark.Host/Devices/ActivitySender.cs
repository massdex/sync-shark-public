using System.Collections.Concurrent;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Host.Presentation;

namespace SyncShark.Host;

/// <summary>Copies this device's run logs and its record to the device history of each connected account, and answers the requests of other devices there.
/// It writes and deletes only this device's own files. What fails goes to the app log and is tried again; no pair waits for it.</summary>
internal sealed class ActivitySender(Host host, DeviceStore store, Func<IReadOnlyList<string>> connected)
{
    private readonly ConcurrentDictionary<string, Account> accounts = new();
    internal DeviceStore Store => store;

    /// <summary>A pair that syncs with the account has written a line to its log.</summary>
    internal void Written(string account, RunEvent line)
    {
        if (!accounts.TryGetValue(account, out var sending)) return;
        // A line that only records a wait goes with the next change: a slow-down that sending causes must not cause more sending.
        if (line.Kind != RunEventKind.Wait && ActivityMatch.Shown(ActivityFilter.AllActivity, line.Kind, RunHistory.Read(line) != null, statusFailure: false)) sending.Changed = true;
        sending.Wake();
    }

    /// <summary>The state of this device's pairs can have changed: compares the record of each account that is being sent to, or of the one named, with what it holds.</summary>
    internal void Compare(string? account)
    {
        foreach (var (id, sending) in accounts)
            if (account == null || id == account) sending.Compare();
    }

    /// <summary>Sends for each account that is connected now, whose record can have changed; while <paramref name="held"/>, for none. What was tried stays known until the account is disconnected.</summary>
    internal async Task AttendAsync(bool held)
    {
        IReadOnlyList<string> now = [];
        try { if (!held) now = connected(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            LogFiles.Report(nameof(ActivitySender), e);
            return;
        }
        await Task.WhenAll(accounts.Where(item => !now.Contains(item.Key)).Select(async item =>
        {
            await item.Value.StopAsync();
            if (!held) accounts.TryRemove(item.Key, out _);
        }));
        foreach (var id in now) accounts.GetOrAdd(id, _ => new(host, store, id)).Start();
    }

    // One run log in Dropbox: its pieces there as last known, and how much of the log they cover; nothing of it before the log was gone through once.
    private sealed class SentLog
    {
        internal readonly Dictionary<int, RemoteFacts> Pieces = [];
        internal long Length;
    }

    // One account: a single loop compares, sends and listens in turn, so nothing here but the three signals is shared between threads.
    private sealed class Account(Host host, DeviceStore store, string id)
    {
        private readonly LogFiles files = new();
        private readonly RetryWait retries = new();
        private readonly Dictionary<string, bool> own = [];
        private readonly ConcurrentDictionary<(string Pair, string Run), SentLog> logs = [];
        // The version of each device's request: the newest seen, and the one a try has used up.
        private readonly Dictionary<string, string> asked = [];
        private Dictionary<string, string> answered = [];
        private (DeviceRecord? Sent, RemoteFacts? Facts) record;
        private long? tried;
        private bool compared;
        private ActivityFolder? folder;
        private CancellationTokenSource? stop;
        private Task running = Task.CompletedTask;
        private TaskCompletionSource wake = Signal();
        private volatile bool redefined;
        internal volatile bool Changed;

        private TimeProvider Clock => host.Settings.Clock;
        private DateTimeOffset Oldest => Clock.GetUtcNow() - TimeSpan.FromDays(host.Settings.LogRetentionDays);
        private bool Waiting => Changed || !compared;
        private bool Rested => tried is not { } at || Clock.GetElapsedTime(at) >= TimeSpan.FromMinutes(host.Settings.DeviceHistorySendMinutes);
        private bool Due => Rested || asked.Except(answered).Any();

        private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void Wake() => Interlocked.Exchange(ref wake, Signal()).TrySetResult();

        internal void Compare()
        {
            redefined = true;
            Wake();
        }

        internal void Start()
        {
            Compare();
            if (stop != null) return;
            stop = new();
            var ct = stop.Token;
            running = Task.Run(() => RunAsync(ct));
        }

        internal async Task StopAsync()
        {
            if (stop == null) return;
            try { await stop.CancelAsync(); }
            finally
            {
                await running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                stop.Dispose();
                stop = null;
            }
        }

        private async Task RunAsync(CancellationToken ct)
        {
            while (true)
            {
                var woken = Volatile.Read(ref wake).Task;
                try
                {
                    if (redefined || Waiting)
                    {
                        redefined = false;
                        await SendAsync(ct);
                    }
                }
                catch (Exception e) when (e is not OutOfMemoryException && !ct.IsCancellationRequested)
                {
                    LogFiles.Report(nameof(ActivitySender), e);
                    (compared, folder) = (false, null);
                    Tried();
                }
                if (Waiting) await ListenAsync(ct);
                else await woken.WaitAsync(ct);
            }
        }

        // A failed try counts in full, so a full or unreachable Dropbox is not tried at every line.
        private void Tried() => (tried, answered) = (Clock.GetTimestamp(), new(asked));

        private async Task<ActivityFolder> OpenAsync(CancellationToken ct) => folder ??= new((await host.Providers.ProviderAsync(id, ct)).Files!.ForHome());

        private async Task SendAsync(CancellationToken ct)
        {
            // A change while this snapshot is being made belongs to the next send.
            var checkRecord = !Waiting;
            var due = Due;
            if (!checkRecord && !due) return;
            var compare = !compared;
            if (!checkRecord) (compared, Changed) = (false, false);
            await OpenAsync(ct);
            if (compare) await CompareAsync(ct);
            List<(string Pair, string Run, string Path, long Length)> changes = [];
            var next = await NewRecordAsync(changes, ct);
            if (checkRecord)
            {
                if (next == null) return;
                if (!due) { Changed = true; return; }
                compared = false;
            }
            if (next is { } made)
                record = (made.Record, await WriteAsync(DevicePaths.Record(store.DeviceId()), made.Bytes, Clock.GetUtcNow(), record.Facts, ct));
            foreach (var (pair, run, path, length) in changes) await SendLogAsync(pair, run, path, length, ct);
            compared = true;
        }

        // Learns what this device has in Dropbox, and deletes there what is older than the logs are kept.
        private async Task CompareAsync(CancellationToken ct)
        {
            logs.Clear();
            record.Facts = null;
            List<(string Path, string Version)> expired = [];
            var last = default(RemotePage);
            await foreach (var page in folder!.ListAsync(DevicePaths.Folder(store.DeviceId()), retry: false, ct))
            {
                last = page;
                foreach (var entry in page.Entries)
                {
                    if (entry.Facts is not { Rev: { } version } facts) continue;
                    var name = PathNames.Name(entry.Path);
                    if (name == ResourceNames.DeviceRecordFile) record.Facts = facts;
                    if (DevicePaths.PieceOf(name) is not var (pair, run, number)) continue;
                    if (DateTimeOffset.FromUnixTimeSeconds(facts.Modified) - folder.ClockOffset < Oldest) expired.Add((DevicePaths.Piece(store.DeviceId(), pair, run, number), version));
                    else logs.GetOrAdd((pair, run), _ => new()).Pieces[number] = facts;
                }
            }
            if (last is { HasMore: true })
            {
                // The folder went away between two pages: nothing in it is there any more.
                logs.Clear();
                expired.Clear();
                record.Facts = null;
            }
            var deleted = await folder.DeleteAsync(expired, ct);
            // The whole batch has already run, including the entries after a failure.
            foreach (var (file, result) in expired.Zip(deleted))
                LogFiles.Result(nameof(ActivitySender), result.Outcome.ToString(), file.Path, result.Error ?? "");
            foreach (var (file, result) in expired.Zip(deleted)) Confirm(file.Path, result, ct);
            if (record.Facts is not { } listed || record.Sent != null && await folder.HoldsAsync(listed, record.Sent.Write(), ct)) return;
            // An earlier start sent it: it names the pairs that have left the account since.
            await using var content = store.Stage();
            await folder.DownloadAsync(DevicePaths.Record(store.DeviceId()), listed, content, ct);
            try { record.Sent = await DeviceRecord.ReadAsync(content, ct); }
            catch (InvalidDataException) { record.Sent = null; } // Damaged by someone else; it is written again.
        }

        // Take one snapshot for the account. Even a log with no pieces yet keeps its pair's last published name.
        private async Task<(DeviceRecord Record, byte[] Bytes)?> NewRecordAsync(List<(string Pair, string Run, string Path, long Length)> changes, CancellationToken ct)
        {
            var kept = logs.Where(log => log.Value.Pieces.Count != 0).Select(log => log.Key.Pair).ToHashSet();
            foreach (var (pair, run, file) in LogFiles.Kept(host.Logs))
            {
                if (!ResourceNames.IsId(run)) continue;
                // A directory entry can still give the old length while the writer has the log open.
                var length = files.Length(file.FullName);
                if (length == 0 || !await IsOwnAsync(file.FullName, length, ct)) continue;
                kept.Add(pair);
                if (!logs.TryGetValue((pair, run), out var sent) || sent.Length != length) changes.Add((pair, run, file.FullName, length));
            }
            var pairs = host.Store?.Notices.Report(id, host.Settings.StoragePageSize, ct) ?? [];
            List<DevicePair> report = [];
            foreach (var (pair, total, first) in pairs) report.Add(await ReportedAsync(pair, total, first, ct));
            var made = DeviceRecord.Of(store.DeviceId(), host.DeviceName(host.AppSettings)!, pairs.ToDictionary(row => row.Pair.Id, row => row.Pair.Name), kept, record.Sent).Reporting(report);
            return record.Facts is { } listed && await folder!.HoldsAsync(listed, made.Bytes, ct) ? null : made;
        }

        // Names of folders and reasons only: no full path, no detail of an error and no time, so the same facts give the same bytes.
        private async Task<DevicePair> ReportedAsync(PairDef pair, long total, IReadOnlyList<Notice> first, CancellationToken ct)
        {
            var full = (await new PairReads(host).Info(pair, definitionOnly: true, ct)).Phase == nameof(PairPhase.DiskFull);
            return new(pair.Id, Path.GetFileName(Path.TrimEndingDirectorySeparator(pair.LocalRoot)) is { Length: > 0 } local ? local : pair.LocalRoot,
                PathNames.Name(pair.RemoteRoot) is { Length: > 0 } remote ? remote : FolderPicker.Location,
                pair.Rules.Paused, full || total != 0, total, [.. first.Select(notice => new DeviceNotice(notice.Path, notice.Error))]);
        }

        private async Task SendLogAsync(string pair, string run, string path, long length, CancellationToken ct)
        {
            var log = logs.GetOrAdd((pair, run), _ => new());
            var first = log.Length == 0 ? 0 : log.Pieces.Keys.DefaultIfEmpty().Max();
            await foreach (var piece in ActivityPieces.CutAsync(path, first, host.Settings, ct, log.Length == 0 ? log.Pieces : null, Oldest, length))
            {
                var listed = log.Pieces.GetValueOrDefault(piece.Number);
                if (listed != null && await folder!.HoldsAsync(listed, piece.Content, ct)) continue;
                log.Pieces[piece.Number] = await WriteAsync(DevicePaths.Piece(store.DeviceId(), pair, run, piece.Number), piece.Content, piece.Written, listed, ct);
            }
            log.Length = length;
        }

        // Its first line names the account a log belongs to, wherever its pair syncs now; a log without that line is never sent.
        private async Task<bool> IsOwnAsync(string path, long length, CancellationToken ct)
        {
            if (own.TryGetValue(path, out var known)) return known;
            await foreach (var (text, _, _) in files.Positioned(path, 0, length, host.Settings.LogReadBufferBytes, ct))
                return own[path] = RunEvent.TryParseStored(text, out _, out var first) && first is { Kind: RunEventKind.Stage, What: LogLine.LogAccount } && first.Detail == id;
            return false;
        }

        private async Task<RemoteFacts> WriteAsync(string path, byte[] content, DateTimeOffset written, RemoteFacts? over, CancellationToken ct)
        {
            Tried();
            var result = await folder!.WriteAsync(path, content, written, over?.Rev, ct);
            Confirm(path, result, ct);
            LogFiles.Result(nameof(ActivitySender), nameof(Outcome.Done), path);
            return result.Facts!;
        }

        private static void Confirm(string path, WriteResult result, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (result.Outcome != Outcome.Done) throw new IOException(string.Join(LogLine.FactSeparator, path, result.Outcome, result.Error));
        }

        // Follows the requests from where their list ends, so that none falls in between, until a try is due.
        private async Task ListenAsync(CancellationToken ct)
        {
            using var over = CancellationTokenSource.CreateLinkedTokenSource(ct);
            string? place = null;
            do
            {
                var hearing = HearAsync(place, over.Token);
                while (true)
                {
                    var woken = Volatile.Read(ref wake).Task;
                    if (Rested || hearing.IsCompleted) break;
                    await Task.WhenAny(hearing, woken);
                }
                if (!hearing.IsCompleted) await over.CancelAsync();
                try { place = await hearing; }
                catch (Exception e) when (e is not OutOfMemoryException && over.IsCancellationRequested && !ct.IsCancellationRequested) { return; }
            } while (!Due);
        }

        // One list of the requests, or one held connection from a place on. Gives the next place, or none when the list has to be asked for again.
        private async Task<string?> HearAsync(string? place, CancellationToken ct)
        {
            await retries.WaitAsync(host.Settings.Backoff.RetryDelay, Clock, ct);
            try
            {
                var top = await OpenAsync(ct);
                var last = default(RemotePage);
                await foreach (var page in place == null ? top.ListAsync(DevicePaths.Root, retry: true, ct) : top.FollowAsync(DevicePaths.Root, place, ct))
                {
                    last = page;
                    foreach (var entry in page.Entries)
                        if (entry.Facts?.Rev is { } version && DevicePaths.RequestOf(PathNames.Name(entry.Path)) is var (device, asking) && device == store.DeviceId()) asked[asking] = version;
                }
                if (last is { HasMore: false })
                {
                    retries.Succeeded();
                    return last.Cursor;
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException && !ct.IsCancellationRequested)
            {
                LogFiles.Report(nameof(ActivitySender), e);
                folder = null;
            }
            retries.Failed();
            return null;
        }
    }
}
