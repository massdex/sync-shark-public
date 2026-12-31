using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Host;
using SyncShark.Host.Presentation;

namespace SyncShark.Core.Tests.Host;

/// <summary>The folder layout, the device record and the pieces of the device history, and the store of what is downloaded.</summary>
internal static class DeviceFormatChecks
{
    private const string Own = "0123456789abcdef0123456789abcdef", Other = "f00d0000000000000000000000000006", Run1 = "f00d0000000000000000000000000003";
    private const string OldPair = "pair123456789abcd", Account = "connection-000000000000000000000000";
    private const string Reserved = "/Sync Shark Activity/";
    // An empty or malformed ID in every form that could lead out of a folder or meet another device's file.
    private static readonly string[] BadIds = ["", " ", ".", "..", "../" + Own, Own + "/x", Own + "\\x", "/", Own.ToUpperInvariant(), Own[1..], Own + "0", Own + "-" + Other, "{" + Own[2..] + "}"];

    public static Task Run() => Check.All(
        new(nameof(OwnPaths), () => { OwnPaths(); return Task.CompletedTask; }),
        new(nameof(ListedNames), () => { ListedNames(); return Task.CompletedTask; }),
        new(nameof(Record), Record),
        new(nameof(Report), Report),
        new(nameof(DamagedReport), DamagedReport),
        new(nameof(LongRecord), LongRecord),
        new(nameof(LongRecordInDropbox), LongRecordInDropbox),
        new(nameof(LargeTotal), LargeTotal),
        new(nameof(OtherVersions), OtherVersions),
        new(nameof(ReportOnTheWire), () => { ReportOnTheWire(); return Task.CompletedTask; }),
        new(nameof(SameReport), () => { SameReport(); return Task.CompletedTask; }),
        new(nameof(ScopedLogs), ScopedLogs),
        new(nameof(ReportWords), () => { ReportWords(); return Task.CompletedTask; }),
        new(nameof(RecordPairs), () => { RecordPairs(); return Task.CompletedTask; }),
        new(nameof(RecordNamesOnce), () => { RecordNamesOnce(); return Task.CompletedTask; }),
        new(nameof(Pieces), () => RunLogChecks.InFolder(Pieces)),
        new(nameof(GrowingLog), () => RunLogChecks.InFolder(GrowingLog)),
        new(nameof(DamagedPiece), () => RunLogChecks.InFolder(DamagedPiece)),
        new(nameof(LargePiece), () => RunLogChecks.InFolder(LargePiece)),
        new(nameof(JoinedLog), () => RunLogChecks.InFolder(JoinedLog)),
        new(nameof(KeptLogs), () => RunLogChecks.InFolder(KeptLogs)),
        new(nameof(DeviceId), () => RunLogChecks.InFolder(DeviceId)),
        new(nameof(ClearedStore), () => RunLogChecks.InFolder(ClearedStore)),
        new(nameof(Folder), () => RunLogChecks.InFolder(Folder)),
        new(nameof(Following), Following));

    private static async Task<bool> Throws<T>(Func<Task> call) where T : Exception
    {
        try { await call(); return false; } catch (T) { return true; }
    }
    private static bool Throws<T>(Action call) where T : Exception
    {
        try { call(); return false; } catch (T) { return true; }
    }

    private static void OwnPaths()
    {
        Check.Require(DevicePaths.Record(Own) == Reserved + Own + "/device.json" && DevicePaths.Piece(Own, OldPair, Run1, 12) == Reserved + Own + "/" + OldPair + "-" + Run1 + "-12.log.gz" &&
            DevicePaths.Request(Other, Own) == Reserved + "request-" + Other + "-" + Own, "The layout that devices share changed");
        foreach (var bad in BadIds)
            foreach (var (name, build) in new (string, Func<string>)[] {
                ("folder", () => DevicePaths.Folder(bad)), ("record", () => DevicePaths.Record(bad)), ("piece's device", () => DevicePaths.Piece(bad, OldPair, Run1, 0)),
                ("piece's run", () => DevicePaths.Piece(Own, OldPair, bad, 0)), ("device asked", () => DevicePaths.Request(bad, Own)), ("device asking", () => DevicePaths.Request(Other, bad)) })
                Check.Require(Throws<ArgumentException>(() => build()), $"'{bad}' as {name} made a path");
        foreach (var bad in new[] { "", ".", "..", "../x", "a/b", "a\\b", "a-b", "A", "a.b", "a b" })
            Check.Require(Throws<ArgumentException>(() => DevicePaths.Piece(Own, bad, Run1, 0)), $"'{bad}' as a pair made a path");
        Check.Require(Throws<ArgumentException>(() => DevicePaths.Piece(Own, OldPair, Run1, -1)), "A negative piece number made a path");
    }

    private static void ListedNames()
    {
        Check.Require(DevicePaths.PieceOf(PathNames.Name(DevicePaths.Piece(Own, OldPair, Run1, 12))) == (OldPair, Run1, 12) &&
            DevicePaths.RequestOf(PathNames.Name(DevicePaths.Request(Other, Own))) == (Other, Own), "A name was not read as it was written");
        var log = OldPair + "-" + Run1;
        foreach (var name in new[] { "", "device.json", log + ".log.gz", log + "-1.log", log + "-01.log.gz", log + "-+1.log.gz", log + "--1.log.gz", log + "-1-1.log.gz", log + "-.log.gz",
            log + "-99999999999.log.gz", log + "-1.LOG.GZ", "-" + Run1 + "-1.log.gz", "..\\" + log + "-1.log.gz", "P-" + Run1 + "-1.log.gz", OldPair + "-" + Own.ToUpperInvariant() + "-1.log.gz" })
            Check.Require(DevicePaths.PieceOf(name) == null, $"'{name}' was read as a piece");
        foreach (var name in new[] { "", Own, "request", "request-" + Own, "request-" + Own + "-" + Other + "-" + Own, "Request-" + Own + "-" + Other, "request-" + Own + "-x" })
            Check.Require(DevicePaths.RequestOf(name) == null, $"'{name}' was read as a request");
    }

    private static Task<DeviceRecord> Read(string json) => DeviceRecord.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(json)), default);

    private static async Task Record()
    {
        var made = DeviceRecord.Of(Own, "Desk \"1\"", new Dictionary<string, string> { [OldPair] = "Pair A" }, [], null);
        var read = await DeviceRecord.ReadAsync(new MemoryStream(made.Write()), default);
        Check.Require(read with { Pairs = made.Pairs } == made && read.Pairs.SequenceEqual(made.Pairs) && read is { Format: 1, IsNewer: false } &&
            read.Device == DeviceWords.Device && read.Bin == DeviceWords.Bin && read.Write().SequenceEqual(made.Write()), "The device record did not come back as it was written");
        const string known = "\"id\":\"i\",\"name\":\"n\",\"device\":\"d\",\"bin\":\"b\"";
        var more = await Read("{\"format\":1,\"later\":{},"+known+",\"pairs\":[{\"id\":\"a\",\"name\":\"A\",\"later\":1}]}");
        Check.Require(more is { Name: "n", Device: "d", Bin: "b", Pairs: [{ Id: "a", Name: "A" }] }, "A field the app does not know spoiled the record");
        var newer = await Read("""{"format":2,"id":"i","name":"n","pairs":7}""");
        Check.Require(newer is { IsNewer: true, Id: "i", Name: "n", Pairs: [] }, "A newer format lost the device's name");
        foreach (var bad in new[] { "", "null", "[]", "{", "{}", "{\"format\":1,\"id\":\"i\",\"name\":\"n\"}", "{\"format\":1,\"id\":\"i\",\"name\":null,\"device\":\"d\",\"bin\":\"b\",\"pairs\":[]}",
            "{\"format\":2,\"id\":\"i\"}", "{\"format\":1," + known + ",\"pairs\":[null]}", "{\"format\":1," + known + ",\"pairs\":[{\"id\":\"../a\",\"name\":\"A\"}]}",
            "{\"format\":1," + known + ",\"pairs\":[{\"id\":\"\",\"name\":\"A\"}]}", "{\"format\":1," + known + ",\"pairs\":[{\"id\":\"a\",\"name\":\"A\"},{\"id\":\"a\",\"name\":\"B\"}]}" })
            Check.Require(await Throws<InvalidDataException>(() => Read(bad)), $"A damaged record was read: {bad}");
    }

    // Two pairs, one of which is a whole drive with the whole Dropbox, and one notice of the pair itself.
    private const string PlainRecord = """{"format":1,"id":"0123456789abcdef0123456789abcdef","name":"Device A","device":"PC","bin":"private recovery bin","pairs":[{"id":"a","name":"Pair A"},{"id":"b","name":"Pair B"}]""";
    private const string PairRows = """[{"id":"a","local":"D:\\","remote":"/","paused":false,"attention":true,"total":3,"preview":[{"path":null,"code":"FailLocalNoSpace"}]},{"id":"b","local":"Folder","remote":"Folder","paused":true,"attention":false,"total":0,"preview":[]}]""";
    private const string ReportedRecord = PlainRecord + ",\"report\":" + PairRows + "}";
    private static readonly DevicePair[] Rows = [new("a", "D:\\", "/", false, true, 3, [new(null, "FailLocalNoSpace")]), new("b", "Folder", "Folder", true, false, 0, [])];
    private static DeviceRecord Plain() => new(1, Own, "Device A", "PC", "private recovery bin", [new("a", "Pair A"), new("b", "Pair B")]);
    private static string Text(DeviceRecord record) => Encoding.UTF8.GetString(record.Write());
    private static bool Same(IReadOnlyList<DevicePair>? found, IReadOnlyList<DevicePair> expected) => JsonSerializer.Serialize(found) == JsonSerializer.Serialize(expected);

    private static async Task Report()
    {
        Check.Require(Text(Plain()) == PlainRecord + "}", "Without a report the bytes of the record changed: " + Text(Plain()));
        Check.Require(Text(Plain() with { Report = Rows }) == ReportedRecord, "The report is written as " + Text(Plain() with { Report = Rows }));
        var read = await Read(ReportedRecord);
        Check.Require(Same(read.Report, Rows) && Text(read) == ReportedRecord, "The report, with a whole drive and the whole Dropbox in it, did not come back as it was written");
        Check.Require((await Read(PlainRecord + "}")).Report is null, "A record without a report has one");
        var none = await Read(PlainRecord + ",\"report\":[]}");
        Check.Require(none.Report is { Count: 0 } && Text(none) == PlainRecord + ",\"report\":[]}", "A device without current pairs reads as one that has not reported");
        Check.Require(Same((await Read(PlainRecord + ",\"report\":" + PairRows.Replace("\"paused\"", "\"later\":{},\"paused\"") + "}")).Report, Rows), "A field the app does not know spoiled the report");
        Check.Require(await Read("{\"format\":2,\"id\":\"i\",\"name\":\"n\",\"report\":" + PairRows + "}") is { IsNewer: true, Name: "n", Pairs: [], Report: null }, "The report of a newer format was read");
        Check.Require(await Read(ReportedRecord.Replace("\"format\":1", "\"format\":2")) is { IsNewer: true, Name: "Device A", Device: "", Bin: "", Pairs: [], Report: null }, "More than the name of a newer format was read");
    }

    private static async Task DamagedReport()
    {
        string Changed(string part, string by) => PairRows.Contains(part, StringComparison.Ordinal) ? PairRows.Replace(part, by) : throw new InvalidDataException(part);
        foreach (var damaged in new[] { "null", "7", "{}", "[null]", "[{}]", Changed("\"total\":3", "\"total\":0"), Changed("\"total\":3", "\"total\":\"3\""), Changed("\"id\":\"b\"", "\"id\":\"a\""),
            Changed("\"id\":\"b\"", "\"id\":\"c\""), Changed("\"local\":\"Folder\"", "\"local\":null"), Changed("\"paused\":true,", ""), Changed("\"preview\":[]", "\"preview\":null"),
            Changed("{\"path\":null,\"code\":\"FailLocalNoSpace\"}", "null"), Changed("\"code\":\"FailLocalNoSpace\"", "\"code\":null") })
        {
            var read = await Read(PlainRecord + ",\"report\":" + damaged + "}");
            Check.Require(read.Report is null && read.Name == "Device A" && read.Pairs.SequenceEqual(Plain().Pairs), $"A damaged report was shown, or took the names with it: {damaged}");
        }
    }

    private static byte[] Sized(DeviceRecord record, int size) => (record with { Bin = new('a', size - (record with { Bin = "" }).Write().Length) }).Write();

    private static async Task LongRecord()
    {
        using var fits = new CountedReads(Sized(Plain() with { Report = Rows }, PipeFrame.MaximumPayload));
        Check.Require(Same((await DeviceRecord.ReadAsync(fits, default)).Report, Rows) && fits.Count == 2 * fits.Length, $"A record as long as the largest message was not read whole, or in {fits.Count} bytes");
        using var longer = new CountedReads(Sized(Plain(), PipeFrame.MaximumPayload + 1));
        Check.Require(await Throws<InvalidDataException>(() => DeviceRecord.ReadAsync(longer, default)) && longer.Count == 0, $"A record longer than the largest message was read: {longer.Count} bytes");
    }

    // Such a record gives no name: this device writes its own again, and another one keeps the name that was known.
    private static async Task LongRecordInDropbox()
    {
        var clock = new FakeTimeProvider();
        var cloud = new DeviceSendChecks.Cloud(clock, default);
        await using var fixture = new HostContractChecks.Fixture(cloud: cloud.Box, accountFiles: cloud.Files, clock: clock, systemDeviceName: "Desk");
        var root = fixture.Folder.FullName;
        var commands = new Commands(root, fixture.Commands.Api, new(_ => null, (_, _) => { }, _ => { }));
        commands.Connections.SetConnected(root, ref root, Account, true);
        var store = new DeviceStore(root);
        var own = store.DeviceId();
        static byte[] Long(string id) => Sized(new(1, id, "Foreign", "PC", "", [new("gone", "Foreign")]), PipeFrame.MaximumPayload + 1);
        cloud.Box.User.Create(DevicePaths.Record(own), Long(own));
        cloud.Box.User.Create(DevicePaths.Record(Other), Plain().Write());
        Directory.CreateDirectory(fixture.LogFolder);
        await File.WriteAllLinesAsync(Path.Combine(fixture.LogFolder, "gone-" + Run1 + ".log"), [clock.GetUtcNow().ToString(LogLine.TimestampFormat) + LogLine.FieldSeparator + LogLine.Of(LogLine.StageKind, LogLine.LogAccount, "", Account, LogLine.EndedOutcome)]);
        fixture.Host.Sender = new(fixture.Host, store, () => [Account]);
        await fixture.Start();
        byte[] Sent() => cloud.In(PathNames.Parent(DevicePaths.Record(own)))[PathNames.Name(DevicePaths.Record(own))];
        await HostWaits.Until("the record was written again", () => Sent().Length <= PipeFrame.MaximumPayload);
        Check.Require(await DeviceRecord.ReadAsync(new MemoryStream(Sent()), default) is { Name: "Desk", Pairs: [{ Id: "gone", Name: "gone" }] }, "A name came from this device's own record that is too long");
        var api = new HostApi(fixture.Host, commands);
        async Task<DeviceInfo[]?> Listed() => ApiExchange.Optional<DeviceInfo[]>(await api.Call("device.list", new DeviceList(Account)));
        Check.Require(await Listed() is [{ Name: "Device A", Problem: null }], "The other device was not listed");
        cloud.Box.User.Edit(DevicePaths.Record(Other), Long(Other));
        Check.Require(await Listed() is [{ Name: "Device A", Problem: TextKey.DeviceHistoryIncomplete }], "A record that is too long took the known name of the other device");
    }

    private sealed class CountedReads(byte[] bytes) : MemoryStream(bytes, false)
    {
        internal long Count { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            var read = await base.ReadAsync(buffer, ct);
            Count += read;
            return read;
        }
    }

    private static async Task LargeTotal()
    {
        var json = ReportedRecord.Replace("\"total\":3", "\"total\":3000000000");
        Check.Require(Text(await Read(json)) == json, "A report with more notices than an int can count was lost");
    }

    // The record as 0.4.115 reads it, with its options.
    private sealed record Earlier(int Format, string Id, string Name, string Device, string Bin, IReadOnlyList<DeviceRecord.Pair> Pairs);
    private static readonly JsonSerializerOptions EarlierJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };

    private static async Task OtherVersions()
    {
        var earlier = JsonSerializer.Deserialize<Earlier>((Plain() with { Report = Rows }).Write(), EarlierJson)!;
        Check.Require(earlier is { Format: 1, Id: Own, Name: "Device A", Device: "PC" } && earlier.Pairs.SequenceEqual(Plain().Pairs), "0.4.115 does not read a record with a report");
        // The second is as HarmonyOS writes it.
        foreach (var (json, name, bin) in new[] { (Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes(earlier, EarlierJson)), "Device A", "private recovery bin"),
            ("""{"format":1,"id":"0123456789abcdef0123456789abcdef","name":"Device B","device":"device","bin":"hidden bin","pairs":[{"id":"pair","name":"Pair"}]}""", "Device B", "hidden bin") })
        {
            var read = await Read(json);
            Check.Require(read.Name == name && read.Bin == bin && read.Pairs.Count != 0 && read.Report is null && Text(read) == json, "A record of an earlier version changed: " + json);
        }
    }

    private static void ReportOnTheWire()
    {
        static string Wire<T>(T value) => JsonSerializer.Serialize(value, ApiWire.Json);
        var told = new DeviceActivity(new(Account, Own, "Device A", new Dictionary<string, string>()));
        var before = Wire(told);
        Check.Require(before.EndsWith(",\"latest\":null}", StringComparison.Ordinal), "An arrival without a report changed: " + before);
        Check.Require(Wire(told with { Report = Rows, ChangedAt = Start }) == before[..^1] + ",\"report\":" + PairRows + ",\"changedAt\":\"2026-01-02T03:04:05.678+00:00\"}",
            "The report of an arrival differs from the one in the record: " + Wire(told with { Report = Rows, ChangedAt = Start }));
        Check.Require(Wire(new RunList("a")) == """{"pair":"a","after":null}""" && Wire(new RunLines("a", "l")) == """{"pair":"a","log":"l","after":0,"showFiles":false,"end":null}""",
            "A request for this device's logs changed");
        RunList list = new("a", Account: Account, Device: Own);
        RunLines lines = new("a", "l", Account: Account, Device: Own);
        const string scope = ",\"account\":\"" + Account + "\",\"device\":\"" + Own + "\"}";
        Check.Require(Wire(list).EndsWith(scope, StringComparison.Ordinal) && Wire(lines).EndsWith(scope, StringComparison.Ordinal) &&
            ApiWire.Input<RunList>(JsonSerializer.SerializeToElement(list, ApiWire.Json)) == list && ApiWire.Input<RunLines>(JsonSerializer.SerializeToElement(lines, ApiWire.Json)) == lines,
            "A request for another device's logs lost its account or device");
    }

    // Each member changed alone makes another report, and a copy that came over the wire makes none. How far the reading is, its history and its problem are no part of it.
    private static void SameReport()
    {
        var told = new DeviceActivity(new(Account, Own, "Device A", new Dictionary<string, string> { ["a"] = "Pair A", ["b"] = "Pair B" }, "PC", "bin"), Start, Rows, Start);
        var copy = JsonSerializer.Deserialize<DeviceActivity>(JsonSerializer.Serialize(told, ApiWire.Json), ApiWire.Json)!;
        DeviceActivity Named(params (string Id, string Name)[] pairs) => told with { Device = told.Device with { Pairs = pairs.ToDictionary(p => p.Id, p => p.Name) } };
        DeviceActivity First(DevicePair row) => told with { Report = [row, Rows[1]] };
        DeviceActivity Listed(params DeviceNotice[] notices) => First(Rows[0] with { Preview = notices });
        foreach (var (what, news) in new (string, DeviceActivity)[] {
            ("account", told with { Device = told.Device with { Account = "other" } }), ("ID", told with { Device = told.Device with { Id = Other } }), ("name", told with { Device = told.Device with { Name = "Device B" } }),
            ("word", told with { Device = told.Device with { Word = null } }), ("bin", told with { Device = told.Device with { Bin = null } }),
            ("name of a pair", Named(("a", "Pair A"), ("b", "Pair C"))), ("ID of a pair", Named(("a", "Pair A"), ("c", "Pair B"))), ("pair less", Named(("a", "Pair A"))), ("order of the pairs", Named(("b", "Pair B"), ("a", "Pair A"))),
            ("missing report", told with { Report = null }), ("empty report", told with { Report = [] }), ("row less", told with { Report = [Rows[0]] }), ("order of the rows", told with { Report = [Rows[1], Rows[0]] }),
            ("row's ID", First(Rows[0] with { Id = "c" })), ("row's folder", First(Rows[0] with { Local = "E:\\" })), ("row's Dropbox folder", First(Rows[0] with { Remote = "Folder" })),
            ("pause", First(Rows[0] with { Paused = true })), ("attention", First(Rows[0] with { Attention = false })), ("total", First(Rows[0] with { Total = 4 })),
            ("path of a notice", Listed(new DeviceNotice("a", "FailLocalNoSpace"))), ("reason of a notice", Listed(new DeviceNotice(null, "FailLocalInUse"))), ("notice less", Listed()), ("notice more", Listed(Rows[0].Preview[0], Rows[0].Preview[0])),
            ("missing time", told with { ChangedAt = null }), ("time", told with { ChangedAt = Start.AddTicks(1) }), ("offset of the time", told with { ChangedAt = Start.ToOffset(Start.Offset + TimeSpan.FromHours(1)) }) })
            Check.Require(!OtherDevices.SameReport(news, copy) && !OtherDevices.SameReport(copy, news), "Not seen as another report: " + what);
        foreach (var news in new[] { told, told with { Latest = null }, told with { Reading = true }, told with { RetryAtUtc = Start }, told with { History = 1 }, told with { Busy = true }, told with { Device = told.Device with { Problem = TextKey.RequestFailed } } })
            Check.Require(OtherDevices.SameReport(news, copy) && OtherDevices.SameReport(copy, news), "Seen as another report: " + news);
        Check.Require(OtherDevices.SameReport(null, null) && !OtherDevices.SameReport(null, told) && !OtherDevices.SameReport(told, null), "A message and none are alike");
    }

    // The same pair and log exist here and nothing came from the other device: its answer never shows this device's rows.
    private static async Task ScopedLogs()
    {
        await using var fixture = new HostContractChecks.Fixture();
        await fixture.Start();
        var pair = (await fixture.Add("Pair")).Id;
        var log = fixture.Host.CurrentLog(pair)!.Id;
        var api = new HostApi(fixture.Host, fixture.Commands);
        Check.Require((await api.Call("run.list", new RunList(pair))).IsOk() && (await api.Call("run.lines", new RunLines(pair, log))).IsOk(), "This device's own logs were not read");
        foreach (var (account, device) in new (string?, string?)[] { (Account, Other), (Account, null), (null, Other) })
        {
            ApiResult list = await api.Call("run.list", new RunList(pair, Account: account, Device: device)), lines = await api.Call("run.lines", new RunLines(pair, log, Account: account, Device: device));
            Check.Require(account == null || device == null ? list is { Status: ApiResult.Invalid, Value: null } && lines is { Status: ApiResult.Invalid, Value: null }
                : list is { Status: ApiResult.Partial, Refusal: TextKey.DeviceHistoryOffline } && ApiExchange.Optional<Page<RunInfo>>(list) is { Items.Count: 0, Next: null } && lines is { Status: ApiResult.Missing, Value: null }, $"Logs of device '{device}' in account '{account}' were answered: {list.Status}, {lines.Status}");
        }
    }

    private static void ReportWords() =>
        Check.Require(ClientText.Format(ClientKey.DeviceReport, "today") == "View only. Report last updated today" && ClientText.Get(ClientKey.DeviceNoReport) == "No report yet" &&
            ClientText.Format(ClientKey.DevicePreview, 5, 12) == "First 5 of 12", "The words about a report changed");

    private static void RecordPairs()
    {
        var sent = DeviceRecord.Of(Own, "n", new Dictionary<string, string> { ["b"] = "B here", ["a"] = "A", ["gone"] = "Gone" }, [], null);
        // b has moved to another account and has a new name there, which this record is never told; c has left too, and nothing was sent about it.
        var next = DeviceRecord.Of(Own, "n", new Dictionary<string, string> { ["d"] = "D", ["a"] = "A renamed" }, ["c", "b", "a"], sent);
        Check.Require(next.Pairs.Select(pair => (pair.Id, pair.Name)).SequenceEqual([("a", "A renamed"), ("b", "B here"), ("c", "c"), ("d", "D")]),
            "The pairs of the record are " + string.Join(", ", next.Pairs));
        var same = DeviceRecord.Of(Own, "n", new Dictionary<string, string> { ["a"] = "A renamed", ["d"] = "D" }, ["a", "b", "c"], sent);
        Check.Require(same.Write().SequenceEqual(next.Write()), "The order of the pairs changed the bytes of the record");
    }

    private static void RecordNamesOnce()
    {
        string[] left = [.. Enumerable.Range(0, 20).Select(number => "p" + number)];
        var sent = DeviceRecord.Of(Own, "n", left.ToDictionary(id => id, id => "Name of " + id), [], null);
        var read = 0;
        IEnumerable<DeviceRecord.Pair> Counted() { foreach (var pair in sent.Pairs) { read++; yield return pair; } }
        var next = DeviceRecord.Of(Own, "n", new Dictionary<string, string>(), left, sent with { Pairs = new Listed(Counted()) });
        Check.Require(next.Pairs.SequenceEqual(sent.Pairs) && read == left.Length, $"The names of {left.Length} pairs that left took {read} readings");
    }

    // A list that is read through its sequence only, so that each reading counts.
    private sealed class Listed(IEnumerable<DeviceRecord.Pair> pairs) : IReadOnlyList<DeviceRecord.Pair>
    {
        public DeviceRecord.Pair this[int index] => pairs.ElementAt(index);
        public int Count => pairs.Count();
        public IEnumerator<DeviceRecord.Pair> GetEnumerator() => pairs.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // A log line with what the check expects of it; the times are a minute apart.
    private sealed record Line(string Text, bool Kept, DateTimeOffset? At);
    private static readonly DateTimeOffset Start = new(2026, 1, 2, 3, 4, 5, 678, TimeSpan.Zero);
    private const int Stretch = 400;
    private static readonly EngineSettings Small = SettingsParser.Load() with { DeviceHistoryPieceBytes = Stretch };

    private static List<Line> Sample()
    {
        List<Line> lines = [];
        void Add(string text, bool kept) { var at = Start.AddMinutes(lines.Count); lines.Add(new(at.ToString(LogLine.TimestampFormat) + LogLine.FieldSeparator + text + "\r\n", kept, at)); }
        void File(string path) => Add(LogLine.Effect(nameof(Op.Upload), path, "", nameof(Outcome.Done), 5), true);
        void Hidden() => Add(LogLine.Of(LogLine.StageKind, nameof(TextKey.StageRepair), "", "", LogLine.InProgressOutcome), false);
        Add(LogLine.Of(LogLine.StageKind, LogLine.LogAccount, "", Account, LogLine.EndedOutcome), false);
        Add(new RunHistory(RunHistory.AutoSync, LogLine.Requested, Start, RunHistory.Running).Line(), true);
        for (int i = 0; i < 6; i++) File($"Folder/é {i}.txt");
        for (int i = 0; i < 20; i++) Hidden(); // Longer than two stretches: a piece without lines.
        File("after the gap.txt");
        File(new string('x', 3 * Stretch)); // Stretches in which no line begins.
        lines.Add(new("no time and no columns\n", true, null));
        lines.Add(new("torn" + LogLine.TearMarker + "\r\n", true, null));
        Add(LogLine.Of(LogLine.StageKind, nameof(RunHistory), "", "{}", LogLine.EndedOutcome), true); // Damaged; Activity says so.
        Add(LogLine.Of("Wait", "list", "", "", nameof(Outcome.Transient)), true);
        Add(new RunHistory(RunHistory.AutoSync, LogLine.Requested, Start, RunHistory.Completed).Line(), true);
        return lines;
    }
    private static byte[] Bytes(IEnumerable<Line> lines) => Encoding.UTF8.GetBytes(string.Concat(lines.Select(line => line.Text)));
    private static byte[] Kept(IEnumerable<Line> lines) => Bytes(lines.Where(line => line.Kept));
    private static ValueTask<List<ActivityPieces.Piece>> Cut(string path, int first = 0) => ActivityPieces.CutAsync(path, first, Small, default).ToListAsync();

    private static async Task<byte[]> Unpacked(byte[] content)
    {
        using var lines = new MemoryStream();
        await ActivityPieces.UnpackAsync(new MemoryStream(content), lines, default);
        Check.Require(lines.Position == 0, "The unpacked lines do not stand at their start");
        return lines.ToArray();
    }

    private static async Task Pieces(string root)
    {
        Check.Require(SettingsParser.Load().DeviceHistoryPieceBytes == 256 * 1024, "The size of a piece changed, and with it the meaning of every number already sent");
        var path = Path.Combine(root, "log");
        var lines = Sample();
        // Hidden lines at the end and a line still being written: neither makes a piece.
        var hidden = lines.First(line => !line.Kept);
        await File.WriteAllBytesAsync(path, [.. Bytes(lines), .. Bytes(Enumerable.Repeat(hidden, 20)), .. "half a line"u8]);
        var pieces = await Cut(path);
        List<(Line Line, int Number)> places = [];
        long at = 0;
        foreach (var line in lines) { places.Add((line, (int)(at / Stretch))); at += Encoding.UTF8.GetByteCount(line.Text); }
        var last = places.Last(place => place.Line.Kept).Number;
        Check.Require(pieces.Select(piece => piece.Number).SequenceEqual(Enumerable.Range(0, last + 1)), "The pieces are numbered " + string.Join(",", pieces.Select(piece => piece.Number)));
        foreach (var piece in pieces)
        {
            var own = Kept(places.Where(place => place.Number == piece.Number).Select(place => place.Line));
            Check.Require((await Unpacked(piece.Content)).SequenceEqual(own), $"Piece {piece.Number} does not hold the lines that begin in its stretch");
            // Any gzip reader opens it, also a piece without lines.
            using var plain = new MemoryStream();
            using (var gzip = new GZipStream(new MemoryStream(piece.Content), CompressionMode.Decompress)) gzip.CopyTo(plain);
            Check.Require(piece.Content is [0x1F, 0x8B, ..] && plain.ToArray().SequenceEqual(own), $"Piece {piece.Number} is not a gzip file");
            if (piece.Number != last) Check.Require(piece.Written == places.Last(place => place.Number <= piece.Number && place.Line.At != null).Line.At, $"Piece {piece.Number} carries the time {piece.Written:O}");
        }
        Check.Require((await Task.WhenAll(pieces.Select(piece => Unpacked(piece.Content)))).Count(own => own.Length == 0) >= 3, "The sample has no stretch without lines");
        for (int first = 0; first <= last + 1; first++)
        {
            var again = await Cut(path, first);
            Check.Require(again.Select(piece => piece.Number).SequenceEqual(Enumerable.Range(first, last + 1 - first)) &&
                again.All(piece => piece.Content.SequenceEqual(pieces[piece.Number].Content)), $"Cut from piece {first} on, the same lines gave other pieces");
        }
        Check.Require((await Cut(path, 1000)).Count == 0, "A piece came from behind the end of the log");
    }

    private static async Task GrowingLog(string root)
    {
        var path = Path.Combine(root, "log");
        var lines = Sample();
        List<ActivityPieces.Piece> before = [];
        for (int count = 1; count <= lines.Count; count++)
        {
            await File.WriteAllBytesAsync(path, Bytes(lines.Take(count)));
            var now = await Cut(path);
            Check.Require(now.Count >= before.Count && before.SkipLast(1).Zip(now).All(pair => pair.First.Content.SequenceEqual(pair.Second.Content)), $"Line {count} changed an earlier piece");
            if (before.Count != 0)
            {
                byte[] newest = await Unpacked(now[before.Count - 1].Content), older = await Unpacked(before[^1].Content);
                Check.Require(newest.AsSpan().StartsWith(older), $"Line {count} changed lines that the newest piece already held");
            }
            before = now;
        }
    }

    private static async Task DamagedPiece(string root)
    {
        var path = Path.Combine(root, "log");
        await File.WriteAllBytesAsync(path, Bytes(Sample()));
        var whole = (await Cut(path))[0].Content;
        var store = new DeviceStore(root);
        await store.ReplaceAsync(Account, Own, "a.log", 0, 0, new MemoryStream("before\n"u8.ToArray()), default);
        async Task Append(byte[] content)
        {
            await using var lines = store.Stage();
            await ActivityPieces.UnpackAsync(new MemoryStream(content), lines, default);
            await store.ReplaceAsync(Account, Own, "a.log", 7, 7, lines, default);
        }
        foreach (var damaged in new byte[][] { [], whole[..10], whole[..(whole.Length / 2)], whole[..^1], "no gzip file at all, only text"u8.ToArray() })
            Check.Require(await Throws<InvalidDataException>(() => Append(damaged)), $"A piece cut to {damaged.Length} of {whole.Length} bytes was read as whole");
        var log = Path.Combine(store.Folder(Account, Own), "a.log");
        Check.Require(await File.ReadAllTextAsync(log) == "before\n", "A damaged piece changed the log");
        await Append(whole);
        byte[] added = await Unpacked(whole), both = [.. "before\n"u8, .. added];
        Check.Require((await File.ReadAllBytesAsync(log)).SequenceEqual(both), "A whole piece was not added");
        Check.Require(Directory.GetFiles(Path.Combine(root, ResourceNames.DownloadedHistoryFolder)).Length == 0, "A stage stayed behind");
    }

    // A piece many times larger than a buffer: no step of its way into the log holds it, or the log behind it, whole.
    private static async Task LargePiece(string root)
    {
        var text = new byte[64 * SettingsParser.Load().StreamCopyBufferBytes];
        new Random(1).NextBytes(text);
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(text);
        var cloud = new FakeDropbox(TimeProvider.System);
        var folder = new ActivityFolder(new HomeSpace(cloud, cloud).ForHome());
        var path = DevicePaths.Piece(Own, OldPair, Run1, 0);
        var listed = (await folder.WriteAsync(path, packed.ToArray(), Start, null, default)).Facts!;
        var store = new DeviceStore(root);
        await using var content = store.Stage();
        await using var lines = store.Stage();
        async Task Streams(string step, Func<Task> run)
        {
            var before = GC.GetTotalAllocatedBytes(true);
            await run();
            var bytes = GC.GetTotalAllocatedBytes(true) - before;
            Check.Require(bytes < text.Length / 2, $"{step} {text.Length} bytes took {bytes} bytes of memory");
        }
        await Streams("Downloading", () => folder.DownloadAsync(path, listed, content, default));
        await Streams("Unpacking", () => ActivityPieces.UnpackAsync(content, lines, default));
        await Streams("Adding", () => store.ReplaceAsync(Account, Own, "a.log", 0, 0, lines, default));
        await Streams("Inserting before", () => store.ReplaceAsync(Account, Own, "a.log", 0, 0, new MemoryStream([7]), default));
        Check.Require((await File.ReadAllBytesAsync(Path.Combine(store.Folder(Account, Own), "a.log"))).SequenceEqual((byte[])[7, .. text]), "The large piece did not arrive as it was sent");
    }

    private static async Task JoinedLog(string root)
    {
        var path = Path.Combine(root, "log");
        var lines = Sample();
        await File.WriteAllBytesAsync(path, Bytes(lines));
        var parts = await Task.WhenAll((await Cut(path)).Select(piece => Unpacked(piece.Content)));
        var store = new DeviceStore(root);
        var log = ResourceNames.LogFileName(OldPair + ResourceNames.LogNameSeparator + Run1);
        Task Put(long start, long end, params byte[][] content) => store.ReplaceAsync(Account, Own, log, start, end, new MemoryStream([.. content.SelectMany(part => part)]), default);
        // The second piece first and only half of the last one; then the last one whole, and the first one before them.
        var newest = parts[^1];
        var middle = parts[1..^1].Sum(part => part.Length);
        await Put(0, 0, [.. parts[1..^1], newest[..(newest.Length / 2)]]);
        await Put(middle, middle + newest.Length / 2, newest);
        await Put(0, 0, parts[0]);
        var files = new LogFiles();
        var joined = files.Resolve(store.Folder(Account, Own), OldPair, Run1)!;
        Check.Require((await File.ReadAllBytesAsync(joined)).SequenceEqual(Kept(lines)), "The pieces do not join into the lines of the log");
        await store.ReplaceAsync(Account, Own, log, 0, new FileInfo(joined).Length, new MemoryStream("short\n"u8.ToArray()), default);
        Check.Require(await File.ReadAllTextAsync(joined) == "short\n", "Old lines stayed behind shorter ones");
        foreach (var (start, end) in new[] { (-1L, 0L), (3L, 2L), (0L, 1000L) })
            Check.Require(await Throws<ArgumentOutOfRangeException>(() => Put(start, end, parts[0])), $"Bytes {start} to {end} of a shorter log were replaced");
        Check.Require(await File.ReadAllTextAsync(joined) == "short\n", "A refused change wrote something");
        // Read again as Activity reads any log.
        await Put(0, new FileInfo(joined).Length, parts);
        async Task<List<(string?, bool)>> Rows(string file) => await files.ReadAsync(file, 0, files.Length(file), Small.LogReadBufferBytes, default).ToListAsync();
        var shown = (await Rows(path)).Zip(lines).Where(row => row.Second.Kept).Select(row => row.First);
        Check.Require((await Rows(joined)).SequenceEqual(shown), "The joined log reads differently from the log it came from");
    }

    private static Task KeptLogs(string root)
    {
        Check.Require(!LogFiles.Kept(Path.Combine(root, "none")).Any(), "A folder that does not exist has logs");
        string Name(string pair, string run) => pair + "-" + run + ".log";
        foreach (var name in new[] { Name(OldPair, Run1), Name(OldPair, Own), Name(Other, Run1), Name(OldPair, Run1) + ResourceNames.ActivitySuffix, Run1 + ".log", "unowned.log", Name("Bad", Run1), Name("a-b", Run1) })
            File.WriteAllText(Path.Combine(root, name), "");
        Check.Require(LogFiles.Kept(root).Select(log => (log.Pair, log.Id, log.File.Name)).ToHashSet().SetEquals(
            [(OldPair, Run1, Name(OldPair, Run1)), (OldPair, Own, Name(OldPair, Own)), (Other, Run1, Name(Other, Run1))]), "The kept logs of all pairs are wrong");
        Check.Require(new LogFiles().Retained(root, OldPair).Select(log => log.Id).ToHashSet().SetEquals([Run1, Own]), "The logs of one pair changed");
        return Task.CompletedTask;
    }

    private static async Task DeviceId(string root)
    {
        var id = new DeviceStore(root).DeviceId();
        Check.Require(ResourceNames.IsId(id) && new DeviceStore(root).DeviceId() == id, "The device got another ID at the next start");
        var file = Path.Combine(root, "state", "device-id");
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            Check.Require(Throws<IOException>(() => new DeviceStore(root).DeviceId()), "An ID that could not be read was replaced");
        Check.Require(await File.ReadAllTextAsync(file) == id, "The ID changed while it could not be read");
        // Cut off by a crash before it was ever used.
        await File.WriteAllTextAsync(file, id[..5]);
        var next = new DeviceStore(root).DeviceId();
        Check.Require(ResourceNames.IsId(next) && await File.ReadAllTextAsync(file) == next, "Half an ID was used");
    }

    private static async Task ClearedStore(string root)
    {
        var store = new DeviceStore(root);
        var id = store.DeviceId();
        const string second = "connection-second";
        store.Clear();
        foreach (var account in new[] { Account, second }) await store.ReplaceAsync(account, Other, "a.log", 0, 0, new MemoryStream([1]), default);
        foreach (var bad in new[] { "", ".", "..", "../state", Path.Combine(root, "state") })
        {
            Check.Require(Throws<ArgumentException>(() => store.Clear(bad)), $"'{bad}' was cleared as an account");
            Check.Require(Throws<ArgumentException>(() => store.Folder(Account, bad)) && await Throws<ArgumentException>(() => store.ReplaceAsync(Account, Other, bad, 0, 0, new MemoryStream([1]), default)), $"'{bad}' led out of the store");
        }
        Check.Require(File.Exists(Path.Combine(store.Folder(Account, Other), "a.log")) && File.Exists(Path.Combine(store.Folder(second, Other), "a.log")), "A refused name deleted downloaded logs");
        store.Clear(Account);
        Check.Require(!Directory.Exists(Path.GetDirectoryName(store.Folder(Account, Other))) && File.Exists(Path.Combine(store.Folder(second, Other), "a.log")), "Clearing one account did not clear exactly that account");
        store.Clear();
        Check.Require(Directory.GetDirectories(root).Select(Path.GetFileName).SequenceEqual(["state"]) && new DeviceStore(root).DeviceId() == id, "Clearing the store left logs or took the device's ID");
    }

    private static async Task Folder(string root)
    {
        var store = new DeviceStore(root);
        var cloud = new FakeDropbox(TimeProvider.System);
        var folder = new ActivityFolder(new HomeSpace(cloud, cloud).ForHome());
        var own = DevicePaths.Folder(Own);
        Check.Require(!await folder.ListAsync(own, retry: false, default).AnyAsync(), "A folder that does not exist gave a page");
        async Task<RemoteSeen[]> Listed() => [.. (await folder.ListAsync(own, retry: false, default).ToListAsync()).SelectMany(page => page.Entries)];
        var path = DevicePaths.Piece(Own, OldPair, Run1, 0);
        byte[] first = [1, 2, 3], second = [4, 5];
        async Task<byte[]> Downloaded(RemoteFacts version)
        {
            await using var stage = store.Stage();
            await folder.DownloadAsync(path, version, stage, default);
            var content = new byte[stage.Length];
            await stage.ReadExactlyAsync(content);
            return content;
        }
        var made = await folder.WriteAsync(path, first, Start, null, default);
        await folder.WriteAsync(DevicePaths.Record(Own), second, Start, null, default);
        var entries = await Listed();
        var listed = entries.Single(entry => entry.Path == path).Facts!;
        Check.Require(made.Outcome == Outcome.Done && entries.Length == 2 && listed.Rev == made.Facts!.Rev && listed.Size == first.Length && listed.Modified == Start.ToUnixTimeSeconds(),
            $"The listing lost the version or the time: {listed}");
        Check.Require(await folder.HoldsAsync(listed, first, default) && !await folder.HoldsAsync(listed, second, default) && (await Downloaded(listed)).SequenceEqual(first),
            "The listed hash or version does not lead to the content");
        Check.Require(await Throws<ItemFailedException>(() => Downloaded(listed with { Hash = new string('0', 64) })), "Content that is not the listed one was taken");
        Check.Require((await folder.WriteAsync(path, second, Start, null, default)).Outcome == Outcome.Changed && (await folder.WriteAsync(path, second, Start, "other", default)).Outcome == Outcome.Changed &&
            (await Downloaded(listed)).SequenceEqual(first), "A write that expected another version was not refused");
        var replaced = await folder.WriteAsync(path, second, Start, listed.Rev, default);
        Check.Require(replaced.Outcome == Outcome.Done && (await folder.DeleteAsync([(path, listed.Rev!)], default)).Single().Outcome == Outcome.Changed &&
            (await Listed()).Length == 2, "A file that had changed since was deleted");
        Check.Require((await folder.DeleteAsync([(path, replaced.Facts!.Rev!)], default)).Single().Outcome == Outcome.Done &&
            await Listed() is [var left] && left.Path == DevicePaths.Record(Own), "The delete did not take exactly its file");
    }

    private static async Task Following()
    {
        var cloud = new FakeDropbox(TimeProvider.System);
        var reader = DispatchProxy.Create<IRemoteReader, Connection>();
        var connection = (Connection)(object)reader;
        connection.Inner = cloud;
        var folder = new ActivityFolder(new HomeSpace(reader, cloud).ForHome());
        var own = DevicePaths.Folder(Own);
        string[] paths = [.. Enumerable.Range(0, 5).Select(number => DevicePaths.Piece(Own, OldPair, Run1, number))];
        async Task Write(int number) => Check.Require((await folder.WriteAsync(paths[number], [(byte)number], Start, null, default)).Outcome == Outcome.Done, "The fixture could not write");
        // The reader is never ahead of the caller: it has given no page that the caller does not hold yet.
        async Task<(string[] Paths, string? Cursor)> Taken(IAsyncEnumerable<RemotePage> pages)
        {
            List<RemotePage> taken = [];
            connection.Given = 0;
            await foreach (var page in pages)
            {
                taken.Add(page);
                Check.Require(connection.Given <= taken.Count, $"{connection.Given} pages were read before page {taken.Count} was handed on");
            }
            return ([.. taken.SelectMany(page => page.Entries).Select(entry => entry.Path)], taken.LastOrDefault()?.Cursor);
        }
        await Write(0);
        var (_, cursor) = await Taken(folder.ListAsync(own, retry: false, default));
        Check.Require(connection.Retry is false, "A listing for the page waits out a lost connection");
        // Written after the list and before the wait, on two pages of the fake: neither falls between.
        await Write(1);
        await Write(2);
        var heard = await Taken(folder.FollowAsync(own, cursor!, default));
        Check.Require(heard.Paths.SequenceEqual(paths[1..3]), "Following missed a change: " + string.Join(", ", heard.Paths));
        connection.Quiet = true;
        var quiet = await Taken(folder.FollowAsync(own, heard.Cursor!, default));
        Check.Require(quiet.Paths.Length == 0 && quiet.Cursor == heard.Cursor, "A connection that ended without a change did not return with its place");
        connection.Quiet = false;
        await Write(3);
        await Write(4);
        // Nothing is written from here on, so a new list leads to this same place.
        var place = (await Taken(folder.ListAsync(own, retry: false, default))).Cursor;
        // The place is lost before the first page, then after it: the page already handed on stays, and the whole list follows.
        foreach (var before in new[] { 0, 1 })
        {
            cloud.Faults.Add(new(nameof(IRemoteReader.ContinueAsync), 0, before + 1, FaultKind.CursorReset));
            var again = await Taken(folder.FollowAsync(own, heard.Cursor!, default));
            Check.Require(again.Paths[..before].SequenceEqual(paths[3..(3 + before)]) && again.Paths[before..].Order().SequenceEqual(paths) && place != null && again.Cursor == place && connection.Retry is true,
                $"A place lost after {before} pages was not replaced by a new list and its place {place}: {again.Cursor} after " + string.Join(", ", again.Paths));
        }
        cloud.Faults.Add(new(nameof(IRemoteReader.ContinueAsync), 0, 1, FaultKind.CursorReset));
        Check.Require(await Taken(folder.FollowAsync(DevicePaths.Folder(Other), heard.Cursor!, default)) is { Paths.Length: 0, Cursor: null }, "A folder that is gone gave a page");
        foreach (var pages in new Func<CancellationToken, IAsyncEnumerable<RemotePage>>[] { ct => folder.ListAsync(own, retry: false, ct), ct => folder.FollowAsync(own, heard.Cursor!, ct) })
        {
            using var stop = new CancellationTokenSource();
            Check.Require(await Throws<OperationCanceledException>(async () => { await foreach (var _ in pages(stop.Token)) stop.Cancel(); }), "A cancelled reading went on to the next page");
        }
    }

    /// <summary>The fake's reader, whose held connection can end without a change.</summary>
    public class Connection : DispatchProxy
    {
        internal IRemoteReader Inner = null!;
        internal bool Quiet;
        internal bool? Retry;
        internal int Given;

        private async IAsyncEnumerable<RemotePage> Counted(IAsyncEnumerable<RemotePage> pages)
        {
            await foreach (var page in pages) { Given++; yield return page; }
        }

        private async Task<RemotePage> Counted(Task<RemotePage> reading)
        {
            var page = await reading;
            Given++;
            return page;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IRemoteReader.ChildrenAsync)) Retry = (bool)args![2]!;
            if (Quiet && method.Name == nameof(IRemoteReader.WaitForChangeAsync)) return Task.FromResult(false);
            return method.Invoke(Inner, args) switch
            {
                IAsyncEnumerable<RemotePage> pages => Counted(pages),
                Task<RemotePage> reading => Counted(reading),
                var answer => answer
            };
        }
    }
}
