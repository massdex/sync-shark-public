using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;

namespace SyncShark.Host;

/// <summary>What is known and downloaded of one device of one account since the start. Whoever changes or reads the logs has it alone.</summary>
internal sealed class DeviceDownloads(string account, string id)
{
    internal sealed record Description(string Rev, DeviceRecord Record);

    /// <summary>One run log: its pieces in Dropbox as last listed, and those joined here with the length of their lines.</summary>
    internal sealed class Log(string pair, string run)
    {
        internal readonly string Pair = pair, Run = run;
        internal readonly SortedDictionary<int, RemoteFacts> Listed = [];
        internal readonly SortedList<int, (string Rev, long Length)> Held = [];
        internal DateTimeOffset? Latest;
        /// <summary>The ID that clients see; a new one when lines have moved that they may have marked.</summary>
        internal string Shown { get; private set; } = run;
        internal void Renew() => Shown = ResourceNames.NewId();

        /// <summary>Whether a piece that the period needs is not here, or is missing between two others. What is missing before the first one has expired.</summary>
        internal bool Lacks(long since)
        {
            bool Known(int number) => Listed.ContainsKey(number) || Held.ContainsKey(number);
            var first = Listed.Keys.Concat(Held.Keys).DefaultIfEmpty().Min();
            return Listed.Values.Any(file => !Readable(file)) || Needed(since).Any(piece => !Here(piece) || piece.Key > first && !Known(piece.Key - 1));
        }

        internal IEnumerable<KeyValuePair<int, RemoteFacts>> Missing(long since) => Needed(since).Where(piece => !Here(piece));

        // Joins advance in number order. Even when widening, pass each earlier length at most once.
        internal (long Start, long End, bool Tail) Range(int number, FileInfo file, ref int index, ref long offset)
        {
            if (Held.Count == 0) return (0, file.Exists ? file.Length : 0, true);
            var length = Held.GetValueOrDefault(number).Length;
            if (number >= Held.Keys[^1]) return (file.Length - length, file.Length, true);
            while (index < Held.Count && Held.Keys[index] < number) offset += Held.Values[index++].Length;
            return (offset, offset + length, false);
        }
        internal async Task JoinAsync(DeviceStore store, DeviceDownloads device, int number, string revision, string file,
            (long Start, long End, bool Tail) range, FileStream lines, CancellationToken ct)
        {
            var (start, end, tail) = range;
            try { await store.ReplaceAsync(device.Account, device.Id, file, start, end, lines, ct); }
            catch (IOException)
            {
                // A half-written log no longer supports any of its bookmarks.
                Held.Clear();
                Latest = null;
                Renew();
                throw;
            }
            if (!tail || lines.Length < end - start) Renew();
            Held[number] = (revision, lines.Length);
            Latest = null;
        }

        // Later pieces too: a run of the period can have ended after it.
        private IEnumerable<KeyValuePair<int, RemoteFacts>> Needed(long since) => Listed.Where(piece => Readable(piece.Value) && piece.Value.Modified >= since);
        private static bool Readable(RemoteFacts file) => file is { IsFolder: false, Size: >= 0 };
        private bool Here(KeyValuePair<int, RemoteFacts> piece) => Held.GetValueOrDefault(piece.Key).Rev == piece.Value.Rev;
    }

    internal readonly string Account = account, Id = id;
    internal readonly SemaphoreSlim Bringing = new(1);
    private readonly SemaphoreSlim alone = new(1);
    private readonly CancellationTokenSource dropped = new();
    private readonly Dictionary<(string Pair, string Run), Log> logs = [];
    /// <summary>The device's record as last read; it stays when a later one cannot be read.</summary>
    internal Description? Described;
    /// <summary>The record in Dropbox as last listed.</summary>
    internal RemoteFacts? Record { get; private set; }
    /// <summary>The version of this device's request to it.</summary>
    internal string? Request;
    /// <summary>Why the last list is not whole; null when it is.</summary>
    internal TextKey? Unlisted = TextKey.DeviceHistoryOffline;
    internal CancellationToken Dropped => dropped.Token;
    internal IEnumerable<Log> Logs => logs.Values;
    internal bool Empty => Described == null && logs.Values.All(log => log.Held.Count == 0);

    internal async Task<T> Alone<T>(Func<Task<T>> work, CancellationToken ct)
    {
        await alone.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            return await work();
        }
        finally { alone.Release(); }
    }

    /// <summary>Ends every call on it, and returns once none of them writes to the store any more.</summary>
    internal async Task DropAsync()
    {
        await dropped.CancelAsync();
        // The wait is for one step on this disk: whoever comes after it is cancelled.
        await alone.WaitAsync();
        alone.Release();
    }

    /// <summary>Takes over what was listed, in place of the last list when it is all there is. Returns whether it concerned this history.</summary>
    internal bool Note(IReadOnlyList<RemoteSeen> seen, bool all)
    {
        bool heard = all;
        if (all)
        {
            Record = null;
            foreach (var log in logs.Values) log.Listed.Clear();
        }
        foreach (var entry in seen)
        {
            var name = PathNames.Name(entry.Path);
            var facts = entry.Facts is { Rev: not null } file ? file : null;
            if (name == ResourceNames.DeviceRecordFile) { Record = facts; heard = true; }
            if (DevicePaths.PieceOf(name) is not var (pair, run, number)) continue;
            heard = true;
            if (!logs.TryGetValue((pair, run), out var log)) logs.Add((pair, run), log = new(pair, run));
            if (entry.Facts == null) log.Listed.Remove(number);
            else log.Listed[number] = entry.Facts;
        }
        if (heard) Unlisted = TextKey.DeviceHistoryIncomplete;
        return heard;
    }

    /// <summary>Why the activity since a time cannot be shown, or not whole; null when everything sent is here.</summary>
    internal TextKey? Problem(long since) => Described is { Record.IsNewer: true } ? TextKey.DeviceFormatNewer
        : Unlisted ?? (Record == null || Record.Rev != Described?.Rev || logs.Values.Any(log => log.Lacks(since)) ? TextKey.DeviceHistoryIncomplete : null);

    /// <summary>The names of its pairs; a pair without one shows its ID.</summary>
    internal Dictionary<string, string> Names()
    {
        var names = PairNames(Described?.Record);
        foreach (var log in logs.Values) if (log.Held.Count != 0) names.TryAdd(log.Pair, log.Pair);
        return names;
    }

    private static Dictionary<string, string> PairNames(DeviceRecord? record) => record?.Pairs.ToDictionary(pair => pair.Id, pair => pair.Name) ?? [];

    internal DeviceInfo Info(TextKey? problem) => Described?.Record is { } record
        ? new(Account, Id, record.Name, PairNames(record), record.Device, record.Bin, record.IsNewer ? TextKey.DeviceFormatNewer : problem)
        : new(Account, Id, Id, new Dictionary<string, string>(), Problem: problem ?? TextKey.DeviceHistoryIncomplete);
}
