using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>The sample host with one more device in its account; the test decides what arrives and when.</summary>
internal sealed class DeviceHost : ForwardingHost
{
    internal const string LaptopId = "0123456789abcdef0123456789abcdef", PairId = "laptop-pair";
    internal static readonly string Account = ReleasedCommandHost.Sample().Pairs.Single(p => p.Definition.Id == TestHost.DesignPairId).Definition.ConnectionId;
    internal static readonly DeviceInfo Laptop = new(Account, LaptopId, "Laptop", new Dictionary<string, string> { [PairId] = "Laptop pair" }, "notebook", "notebook's bin");
    internal static readonly DeviceInfo Newer = new(Account, LaptopId, Laptop.Name, new Dictionary<string, string>(), "", "", TextKey.DeviceFormatNewer);
    private readonly FakeHostState state = new();
    private readonly FakeRunState log = new("laptop-log", PairId, RunHistory.AutoSync, LogLine.Automatic, DateTimeOffset.Now);
    private readonly ReleasedCommandHost remote;
    internal Func<JsonElement, Task>? Output { get; private set; }
    internal Task<ApiResult>? PendingList { get; set; }
    /// <summary>The account that is no longer connected here.</summary>
    internal string? Disconnected { get; set; }
    internal Task<ApiResult>? Repair { get; set; }
    internal ApiResult? ReadFailure { get; set; }
    /// <summary>Answers a call that reached this device's host; null leaves it to the sample host.</summary>
    internal Func<string, object?, ApiResult?>? Answer { get; set; }
    private TaskCompletionSource<ApiResult> ended = new();

    internal DeviceHost(string outcome = RunHistory.Completed) : base(ReleasedCommandHost.Sample())
    {
        remote = new([new(new(PairId, "Laptop pair", "", "", "", Account, new([], []), null, null), false, null, null, null)], state);
        state.Runs.Add(log.RunId, log);
        Append("Report.txt");
        log.End(outcome, DateTimeOffset.Now);
    }

    internal List<DeviceInfo> Devices { get; } = [Laptop];
    /// <summary>Whether nothing of the device was downloaded yet.</summary>
    internal bool NothingHere
    {
        get;
        set
        {
            field = value;
            state.Runs.Clear();
            if (!value) state.Runs.Add(log.RunId, log);
        }
    }
    internal ApiResult? ListReply { get; set; }
    internal List<DeviceFollow> Follows { get; } = [];
    internal List<ActivityRequest> Reads { get; } = [];
    /// <summary>The account IDs of the account list reads this host was asked for, null for every account.</summary>
    internal List<string?> AccountAsks { get; } = [];
    /// <summary>Holds every account list answer that can include an account other than a disconnected one.</summary>
    internal Task? HeldAccountAnswer { get; set; }
    internal CancellationToken Following { get; private set; }
    /// <summary>Local calls over the full lifetime of this host, including the initial local selection.</summary>
    internal int LocalCalls { get; private set; }

    /// <summary>The lines of its log, as Home reads them.</summary>
    internal ApiResult Lines => TestHost.Lines(log.Lines);
    internal void Append(string name) => log.Append(FakeHostSamples.Effect(Op.Download, name, Side.Local));
    internal void AnotherLog(string name)
    {
        var next = new FakeRunState("another-log", PairId, RunHistory.AutoSync, LogLine.Automatic, log.Lines.Max(l => l.At)!.Value.AddTicks(1));
        state.Runs.Add(next.RunId, next);
        next.Append(FakeHostSamples.Effect(Op.Download, name, Side.Local));
        next.End(RunHistory.Completed, next.StartedAt.AddTicks(next.Position));
    }
    /// <summary>A Repair from before midnight to after it. While only the pieces since midnight are here, its log lacks what came before; the others move its lines, so the log gets another ID.</summary>
    internal void OverMidnight(bool whole, int items)
    {
        DateTimeOffset midnight = DateTime.Today;
        var run = new FakeRunState(whole ? "whole-log" : "cut-log", PairId, RunHistory.Repair, LogLine.Requested, midnight.AddMinutes(-10));
        if (whole) run.Append(FakeHostSamples.Effect(Op.CreateLocalFolder, "before midnight", Side.Local), at: midnight.AddMinutes(-5));
        for (int i = 0; i < items; i++) run.Append(FakeHostSamples.Effect(Op.CreateLocalFolder, "after midnight " + i, Side.Local), at: midnight.AddMinutes(5));
        run.End(RunHistory.Completed, midnight.AddMinutes(10));
        state.Runs.Remove("cut-log");
        state.Runs.Add(run.RunId, run);
    }
    /// <summary>Why the log of the cut run cannot be read; null once it can.</summary>
    internal string? CutLogRefusal { set => state.Runs["cut-log"].LinesRefusalText = value; }
    /// <summary>When the device last changed its report.</summary>
    internal DateTimeOffset? ReportedAt { get; set; }
    /// <summary>What the device sent, at the end of a reading that brought it; null in place of the pairs is no report.</summary>
    internal Task Arrive(DeviceInfo device, DateTimeOffset? latest = null, params DevicePair[]? report)
    {
        History++;
        return Tell(false, device, latest, null, report);
    }
    internal long History { get; set; }
    internal bool Busy { get; set; }
    /// <summary>The whole present state: whether the host reads, what is here, and when a reading goes on that Dropbox makes wait.</summary>
    internal Task Tell(bool? reading, DeviceInfo? device = null, DateTimeOffset? latest = null, DateTimeOffset? retryAt = null, params DevicePair[]? report)
    {
        device ??= Laptop;
        if (device.Pairs.TryGetValue(PairId, out var name)) {
            var pair = state.Pairs[PairId];
            state.Pairs[PairId] = pair with { Definition = pair.Definition with { Name = name } };
        }
        return Output!(JsonSerializer.SerializeToElement(new DeviceActivity(device, latest, report, ReportedAt, reading == true, retryAt, History, Busy || retryAt != null), ApiWire.Json));
    }
    /// <summary>The methods that reached this device's host, reads included.</summary>
    internal List<string> Calls { get; } = [];
    internal static DevicePair Reported(params DeviceNotice[] preview) => new(PairId, "Papers", "/", false, preview.Length != 0, preview.Length, preview);
    internal void End(ApiResult result) => ended.SetResult(result);

    // As the real host: the rows that are here, and that something is missing since the time that the page or its run begins.
    private async Task<ApiResult> Page(string method, ActivityRequest read, Func<JsonElement, Task> output, CancellationToken ct)
    {
        var result = await remote.StreamAsync(method, read, output, ct);
        return result.Status is ApiResult.Ok or ApiResult.Partial && state.Runs.ContainsKey("cut-log") && (read.Query.Span?.Start.LocalDateTime ?? read.Query.Since) < DateTime.Today
            ? result with { Status = ApiResult.Partial, Refusal = TextKey.DeviceHistoryIncomplete } : result;
    }

    public override Task<ApiResult> StreamAsync<T>(string method, T input, Func<JsonElement, Task> output, CancellationToken ct)
    {
        Calls.Add(method);
        if (input is ActivityRequest { Device: not null } read) {
            Reads.Add(read);
            if (ReadFailure is { } failure) return Task.FromResult(failure);
            return Page(method, read, output, ct);
        }
        if (input is ActivityRequest or Watch) LocalCalls++;
        if (input is not DeviceFollow follow) return Host.StreamAsync(method, input, output, ct);
        Assert.Equal(HostMethods.For<DeviceFollow>(), method);
        Follows.Add(follow);
        Output = output;
        Following = ct;
        ended = new();
        return ended.Task.WaitAsync(ct);
    }

    private async Task<ApiResult> Connected(Task<ApiResult> all)
    {
        var reply = await all;
        return reply with { Value = ApiExchange.Optional<AccountInfo[]>(reply)!.Where(a => a.Id != Disconnected).ToArray() };
    }

    private static async Task<ApiResult> Held(Task<ApiResult> reply, Task hold)
    {
        await hold;
        return await reply;
    }

    public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
    {
        Calls.Add(method);
        if (Answer?.Invoke(method, input) is { } answer) return Task.FromResult(answer);
        if (input is Watch or ActivityRequest) LocalCalls++;
        if (input is AccountList list) {
            AccountAsks.Add(list.Id);
            var reply = Host.Call(method, input, ct);
            if (Disconnected != null) reply = Connected(reply);
            return HeldAccountAnswer != null && list.Id != Disconnected ? Held(reply, HeldAccountAnswer) : reply;
        }
        if (input is RepairPair && Repair != null) return Repair;
        return input is DeviceList deviceList
            ? PendingList ?? Task.FromResult(ListReply ?? new(ApiResult.Ok, Devices.Where(d => deviceList.Account == null || d.Account == deviceList.Account).ToArray()))
            : Host.Call(method, input, ct);
    }
}
