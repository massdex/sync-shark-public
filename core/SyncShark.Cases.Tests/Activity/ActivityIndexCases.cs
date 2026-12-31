using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;
using SyncShark.Host.Presentation;

namespace SyncShark.Cases.Tests.Activity;

/// <summary>Compares indexed Activity with the raw log on the device's own file system. The raw reply is the expected one.</summary>
internal sealed class ActivityIndexCases
{
    private readonly EngineSettings settings = SettingsParser.Load();
    private readonly LogFiles files = new();
    private readonly SyncShark.Host.Host host;
    private readonly string folder, pair = ResourceNames.NewId();
    private readonly DateTimeOffset start = new(DateTime.Today);
    private readonly ActivityRequest open;
    private readonly PairDef definition;
    private ActivityIndex index;
    // Rows the last read judged from the index and from the raw log.
    private int judged, parsed;

    internal ActivityIndexCases(string folder, ILocalFiles local)
    {
        this.folder = folder;
        host = new(_ => throw new InvalidOperationException(), local, (_, _) => throw new InvalidOperationException(), settings) { PublishTopology = _ => { } };
        host.Attach(null, null, "", folder, () => { });
        index = new(files, settings);
        definition = new(pair, "Pair A", "", "", "", "account", new([], []), null, null);
        open = new(ActivityRead.Open, new(DateTime.Today, DateTime.Today.AddDays(1), ActivityFilter.FileChanges, "", [], []), Pair: pair);
    }

    internal string NewLog() => files.Resolve(folder, pair, ResourceNames.NewId())!;
    internal ActivityRequest Search(string words) => open with { Query = open.Query with { Search = words } };

    // Every row has the same width, so work can be compared with bytes.
    internal string Rows(string name, int count) => string.Concat(Enumerable.Range(0, count).Select(i =>
        start.AddMilliseconds(i).ToString("O") + LogLine.FieldSeparator + LogLine.Effect(nameof(Op.Upload), $"folder/{name}-{i:D6}.txt", "", nameof(Side.Remote), 1) + "\n"));

    /// <summary>A new process knows nothing about earlier copies.</summary>
    internal void Restart() => index = new(files, settings);

    /// <summary>The work the index worker does for this pair's retained logs, without its queue.</summary>
    internal async Task Build()
    {
        foreach (var (_, file) in files.Retained(folder, pair)) await index.Extend(file.FullName, file.Length, default);
    }

    internal string[] Logs() => files.Retained(folder, pair).Select(log => log.File.FullName).Order(StringComparer.Ordinal).ToArray();

    /// <summary>The identity, size and write time of every log's copy. A reused copy keeps all three; an empty list means nothing is indexed.</summary>
    internal (uint, ulong, long, long, long)[] Copies() => Logs().Where(index.Available).Select(path => {
        using var copy = LogFiles.ReadLog(path + ResourceNames.ActivitySuffix);
        return LogFiles.Stamp(copy, copy: true);
    }).ToArray();

    /// <summary>Searches every row without a match and proves who judged them: all in the raw log, or all but each log's open interval in the index.</summary>
    internal async Task Miss(int rows, bool indexed)
    {
        var reply = await Read(Search("missing"), indexed);
        Check.Require(reply.IsOk() && reply.Value is ActivityPage { Rows.Length: 0, OlderAvailable: false }, "A search without a match did not read to the end");
        var logs = Logs();
        var width = logs.Sum(files.Length) / rows;
        Check.Require(judged + parsed == rows && (indexed ? parsed * width < 2L * settings.LogReadBufferBytes * logs.Length : judged == 0),
            $"index={indexed}: {judged} rows judged in the index and {parsed} in the raw log, of {rows}");
    }

    internal async Task<ApiResult> Read(ActivityRequest request, bool indexed)
    {
        (judged, parsed) = (0, 0);
        var search = ActivityReader.Matches(request.Query.Search, DeviceWords.Device, DeviceWords.Bin, out var field, out var label);
        var window = new ActivityBlockWindow(settings);
        return await ActivityReader.ReadPage(request, [new(definition, false, null, null, null)], host.RunReader.Runs, (input, ct, previous) => indexed
            ? host.RunReader.Read(input, ct, previous, index, request, definition.Name, field, value => { if (value == nameof(RunEventKind.Effect)) judged++; return label(value); }, window)
            : host.RunReader.Lines(input, ct, previous), settings.StoragePageSize, DeviceWords.Device, DeviceWords.Bin, _ => Task.CompletedTask, default,
            (line, run, name) => { parsed++; return search(line, run, name); });
    }

    private async Task<ActivityPage> Same(ActivityRequest request, string state)
    {
        var raw = await Read(request, indexed: false);
        var indexed = await Read(request, indexed: true);
        Check.Require(ApiWire.ResultFrame(raw).SequenceEqual(ApiWire.ResultFrame(indexed)), $"{state}: the index changed the reply to '{request.Query.Search}'");
        return (ActivityPage)indexed.Value!;
    }

    private async Task SameEverywhere(string state)
    {
        foreach (var words in new[] { "", "selected", "missing", "Pair A" }) await Same(Search(words), state);
        await Same(open with { Query = open.Query with { Path = new("folder", true), Types = [FileGroup.Images] } }, state);
        await Same(open with { Query = open.Query with { Show = ActivityFilter.AllActivity } }, state);
    }

    internal static async Task Replies(string folder, ILocalFiles local)
    {
        var cases = new ActivityIndexCases(folder, local);
        var path = cases.NewLog();
        var copy = path + ResourceNames.ActivitySuffix;
        // Whole seconds survive every file system and .NET's own time resolution.
        var written = DateTime.UnixEpoch.AddSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        await File.WriteAllTextAsync(path, cases.Rows("selected", 1) + cases.Rows("item", cases.settings.StoragePageSize * 3));
        File.SetLastWriteTimeUtc(path, written);
        await cases.Build();
        Check.Require(cases.index.Available(path), "No index was built");
        await cases.SameEverywhere("new index");

        // A changed byte that keeps length and time is invisible to the stamp, so only a reader that skips the original can answer in full.
        void First(char value)
        {
            using (var log = File.OpenWrite(path)) log.WriteByte((byte)value);
            File.SetLastWriteTimeUtc(path, written);
        }
        var first = cases.start.ToString("O")[0];
        First('x');
        Check.Require((await cases.Read(cases.Search("missing"), indexed: false)).Status == ApiResult.Partial, "The raw reader missed a damaged row");
        Check.Require((await cases.Read(cases.Search("missing"), indexed: true)).IsOk(), "The search did not use the index");
        First(first);

        var page = await cases.Same(cases.open, "before growth");
        await File.AppendAllTextAsync(path, cases.Rows("selected-later", 2));
        await cases.SameEverywhere("log grew past the index");
        await cases.Build();
        var older = ActivityClient.ScrollRequest(page.Next, ActivityRead.Older, 1, []);
        await cases.Same(older, "older page across growth");

        async Task Rebuilt(string state)
        {
            await cases.SameEverywhere(state + ", running");
            cases.Restart();
            await cases.SameEverywhere(state + ", restarted");
            await cases.Build();
            Check.Require(cases.index.Available(path), state + ": the index did not come back");
            await cases.SameEverywhere(state + ", rebuilt");
        }
        using (var torn = File.OpenWrite(copy)) torn.SetLength(torn.Length - 1);
        await Rebuilt("torn copy");
        var middle = (int)new FileInfo(copy).Length / 2;
        var bad = (byte)~(await File.ReadAllBytesAsync(copy))[middle];
        using (var damaged = File.OpenWrite(copy)) { damaged.Position = middle; damaged.WriteByte(bad); }
        await Rebuilt("damaged copy");
        Check.Require((await File.ReadAllBytesAsync(copy))[middle] != bad, "The damaged block was kept");
        File.Delete(copy);
        await Rebuilt("missing copy");
        await File.WriteAllTextAsync(path, cases.Rows("replacement", 1));
        var replaced = await cases.Same(cases.open, "shorter log");
        Check.Require(replaced.Rows is [{ Line.Event.Path: "folder/replacement-000000.txt" }], "A stale index kept rows of the old log");
    }

    /// <summary>An open file keeps its stamp when its name goes; another file with the same bytes and time has a different one.</summary>
    internal static void Identity(string folder)
    {
        var path = Path.Combine(folder, ResourceNames.NewId());
        void Write() { File.WriteAllText(path, "same"); File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch); }
        Write();
        using var open = LogFiles.ReadLog(path);
        var stamp = LogFiles.Stamp(open, copy: true);
        File.Move(path, path + ".old");
        Write();
        using var next = LogFiles.ReadLog(path);
        Check.Require(LogFiles.Stamp(open, copy: true) == stamp, "A rename changed the open file's stamp");
        Check.Require(LogFiles.Stamp(next, copy: true) != stamp && stamp.Length == next.Length, "A replacement kept the old file's stamp");
    }

    /// <summary>A copy that could not be written stays unwritten until a restart, however often Activity asks.</summary>
    internal static async Task FailedCopy(string folder, ILocalFiles local)
    {
        var cases = new ActivityIndexCases(folder, local);
        using var limit = new CancellationTokenSource(Check.HangLimit);
        async Task Indexed(string path)
        {
            while (!cases.index.Available(path)) { limit.Token.ThrowIfCancellationRequested(); await Task.Yield(); }
        }
        // The worker takes requests in order, so a later log's index proves that it is done with the earlier ones.
        async Task Asked()
        {
            var later = cases.NewLog();
            await cases.Read(cases.open, indexed: true);
            await File.WriteAllTextAsync(later, cases.Rows("later", cases.settings.StoragePageSize));
            await cases.Read(cases.open, indexed: true);
            await Indexed(later);
        }
        var path = cases.NewLog();
        var copy = path + ResourceNames.ActivitySuffix;
        await File.WriteAllTextAsync(path, cases.Rows("item", cases.settings.StoragePageSize));
        Directory.CreateDirectory(copy);
        cases.index.Start(folder, [cases.definition]);
        try {
            await Asked();
            Check.Require(!cases.index.Available(path), "The fixture did not stop the copy");
            var page = await cases.Same(cases.Search("item"), "copy not written");
            Check.Require(page.Rows.Length == cases.settings.StoragePageSize && page.Rows.All(row => row.Line.Event.Path.StartsWith("folder/item-", StringComparison.Ordinal)),
                "A search lost rows while the copy could not be written");
            Directory.Delete(copy);
            await Asked();
            Check.Require(!File.Exists(copy), "A failed copy was tried again before a restart");
        } finally { await cases.index.Stop(); }
        cases.Restart();
        cases.index.Start(folder, [cases.definition]);
        try { await Indexed(path); } finally { await cases.index.Stop(); }
    }

    internal static bool Available(SyncShark.Host.Host host, string path) => host.Index?.Available(path) == true;
}
