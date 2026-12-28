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
    internal Task<ApiResult>? Repair { get; set; }
    internal ApiResult? ReadFailure { get; set; }
    private TaskCompletionSource<ApiResult> ended = new();

    internal DeviceHost(string outcome = RunHistory.Completed) : base(ReleasedCommandHost.Sample())
    {
        remote = new([new(new(PairId, "Laptop pair", "", "", "", Account, new([], []), null, null), false, null, null, null)], state);
        state.Runs.Add(log.RunId, log);
        Append("Report.txt");
        log.End(outcome, DateTimeOffset.Now);
    }

    internal List<DeviceInfo> Devices { get; } = [Laptop];
    internal ApiResult? ListReply { get; set; }
    internal List<DeviceFollow> Follows { get; } = [];
    internal List<ActivityRequest> Reads { get; } = [];
    internal CancellationToken Following { get; private set; }
    /// <summary>Local calls over the full lifetime of this host, including the initial local selection.</summary>
    internal int LocalCalls { get; private set; }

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
    internal Task Arrive(DeviceInfo device, DateTimeOffset? latest = null) => Output!(JsonSerializer.SerializeToElement(new DeviceActivity(device, latest), ApiWire.Json));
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

    public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
    {
        if (input is Watch or ActivityRequest) LocalCalls++;
        if (input is RepairPair && Repair != null) return Repair;
        return input is DeviceList list
            ? PendingList ?? Task.FromResult(ListReply ?? new(ApiResult.Ok, Devices.Where(d => list.Account == null || d.Account == list.Account).ToArray()))
            : Host.Call(method, input, ct);
    }
}
