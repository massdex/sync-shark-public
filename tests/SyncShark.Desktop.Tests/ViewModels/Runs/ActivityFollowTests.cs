using Massdex.SyncShark.Desktop.Host;
using System.Windows.Threading;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Runs;

/// <summary>Activity follows every chosen log by itself, and a log that fails stops only itself.</summary>
[Collection(nameof(WpfCollection))]
public sealed class ActivityFollowTests(WpfTestApp wpf)
{
    private const string First = "log-01", Second = "log-02";

    /// <summary>"All pairs" shows a new row of each pair, and the title's tooltip names each of them.</summary>
    [Fact]
    public async Task All_pairs_shows_new_rows_of_every_pair_and_names_them()
    {
        using var rig = new Rig(2);
        await rig.Status();
        Assert.Equal(ClientText.Format(ClientKey.ActivityFollowing, "Pair 01, Pair 02"), rig.View.HeaderStatus);
        rig.Write(First, "a");
        rig.Write(Second, "b");
        Assert.Equal(["a", "b"], rig.Files);
        Assert.Null(rig.View.ReadError);
    }

    /// <summary>Lines written while a page is being read come with the next pages, once each and never two pages at a time.</summary>
    [Fact]
    public async Task Two_logs_grow_while_a_page_is_read()
    {
        using var rig = new Rig(2);
        await rig.Status();
        var release = rig.HoldFirstGrowth();
        rig.Write(First, "a1");
        rig.Write(Second, "b");
        rig.Write(First, "a2");
        Assert.Single(rig.Growths);
        Assert.Empty(rig.Files);
        release.SetResult();
        Assert.Equal(["a1", "a2", "b"], rig.Files);
        Assert.Equal([First, Second, First], rig.Growths.Select(q => q.Growth!.Log).ToArray());
        Assert.Equal(1, rig.MostPagesAtOnce);
    }

    /// <summary>A refused wait or a lost page stops one log. The other pair and its next log go on; Retry reads the failed log from its old place.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task One_failed_log_keeps_its_message_while_the_others_go_on(bool wait)
    {
        using var rig = new Rig(2);
        bool broken = true;
        Task<ApiResult>? Lost(string? log) => broken && log == First ? Task.FromResult(new ApiResult(ApiResult.Unknown)) : null;
        if (wait) rig.Answer = q => Lost(q.Log);
        else rig.Page = (q, _) => Lost(q.Growth?.Log);
        await rig.Status();
        rig.Write(First, "a1");
        rig.Write(First, "a2");
        Assert.Equal(ClientText.Get(ClientKey.ActivityUnreadable), rig.View.ReadError);
        var asked = rig.Asked(First);
        Assert.Equal(1, asked);
        Assert.Equal(wait ? 0 : 1, rig.Growths.Count(q => q.Growth!.Log == First));

        rig.Write(Second, "b1");
        rig.End(Second);
        rig.Start("pair-02", "log-03");
        await rig.Status();
        rig.Write("log-03", "b2");
        Assert.Equal(["b1", "b2"], rig.Files);
        Assert.Equal(ClientText.Get(ClientKey.ActivityUnreadable), rig.View.ReadError);
        await rig.View.Retry.ExecuteAsync();
        Assert.NotNull(rig.View.ReadError);

        broken = false;
        await rig.View.Retry.ExecuteAsync();
        var retry = rig.Host.ActivityCalls.Last(q => q.Action == ActivityRead.Retry);
        var failed = Assert.Single(retry.Positions!, p => p.Fault != null);
        Assert.Equal((First, failed.Forward), (failed.Log, failed.FailedRead!.After));
        Assert.Equal(["a1", "a2", "b1", "b2"], rig.Files);
        Assert.Null(rig.View.ReadError);
        rig.Write(First, "a3");
        Assert.Equal(["a1", "a2", "a3", "b1", "b2"], rig.Files);
    }

    /// <summary>Neither a status, nor leaving and returning, nor scrolling down and up asks a refused log again; the log keeps the reason.</summary>
    [Fact]
    public async Task A_refused_wait_is_told_and_not_repeated_by_itself()
    {
        using var log = new FailureLog();
        using var rig = new Rig(2);
        for (int i = 0; i <= TestHost.PageSize; i++) rig.Write(Second, $"row-{i}");
        rig.Answer = q => q.Log == First ? Task.FromResult(new ApiResult(ApiResult.Unsupported)) : null;
        await rig.Status();
        void Told()
        {
            Assert.Equal(ClientText.Get(ClientKey.ActivityUnreadable), rig.View.ReadError);
            Assert.Equal(ClientText.Format(ClientKey.ActivityFollowing, "Pair 02"), rig.View.FollowText);
            Assert.Equal(1, rig.Asked(First));
        }
        Told();
        await rig.Status();
        Told();
        rig.View.SetVisible(false);
        Assert.True(rig.View.Snapshot);
        rig.View.SetVisible(true);
        Told();
        Assert.True(await rig.View.Scroll(ActivityRead.Older, 1));
        Assert.True(rig.View.Snapshot);
        Assert.True(await rig.View.Scroll(ActivityRead.Newer, 1));
        Told();
        Assert.Contains(ApiResult.Unsupported, Assert.Single(log.Lines()));
    }

    /// <summary>A page that was asked for before a log failed cannot take the failure away.</summary>
    [Fact]
    public async Task A_page_in_flight_does_not_lose_the_failure_of_another_log()
    {
        using var rig = new Rig(2);
        var refusal = new TaskCompletionSource<ApiResult>();
        rig.Answer = q => q.Log == First ? refusal.Task : null;
        await rig.Status();
        var release = rig.HoldFirstGrowth();
        rig.Write(Second, "b");
        refusal.SetResult(new(ApiResult.Unknown));
        release.SetResult();
        Assert.Equal(["b"], rig.Files);
        Assert.NotNull(rig.View.ReadError);
        Assert.Equal(1, rig.Asked(First));
    }

    /// <summary>When the shown rows of one log cannot be read again, that log is marked, and the log that grew still brings its row.</summary>
    [Fact]
    public async Task Unreadable_shown_rows_of_one_log_do_not_stop_another()
    {
        using var rig = new Rig(2);
        rig.Write(First, "a");
        await rig.Status();
        rig.Page = (q, _) => {
            if (q.Growth?.Log != Second) return null;
            rig.Page = (_, _) => null;
            var row = q.Anchor!.Single(k => k.Log == First);
            var positions = q.Positions!.Select(p => p.Log != First ? p
                : p with { Fault = ApiResult.Faults.Unreadable, FailedRead = new(p.Pair, p.Log, row.RecordStart, true, row.RecordEnd) }).ToArray();
            return Task.FromResult(new ApiResult(ApiResult.Faults.Partial,
                new ActivityPage([], q with { Action = ActivityRead.Older, Growth = null, Anchor = [], Positions = positions }, false)));
        };
        rig.Write(Second, "b");
        Assert.Contains("b", rig.Files);
        Assert.NotNull(rig.View.ReadError);
        rig.Write(Second, "b2");
        Assert.Contains("b2", rig.Files);
        Assert.Equal(1, rig.Asked(First));
        await rig.View.Retry.ExecuteAsync();
        Assert.Null(rig.View.ReadError);
        Assert.Equal(["a", "b", "b2"], rig.Files);
    }

    /// <summary>A log that ended is read to its last line and never asked again; its successor joins at the next status.</summary>
    [Fact]
    public async Task An_ended_log_is_read_to_its_end_and_its_successor_follows()
    {
        using var rig = new Rig(1);
        await rig.Status();
        var release = rig.HoldFirstGrowth();
        rig.Write(First, "a");
        rig.Write(First, "last");
        rig.End(First);
        release.SetResult();
        Assert.Equal(["a", "last"], rig.Files);
        Assert.True(rig.View.Snapshot);
        var waits = rig.Asked(First);
        rig.Start("pair-01", Second);
        await rig.Status();
        rig.Write(Second, "next");
        Assert.Equal(["a", "last", "next"], rig.Files);
        var pages = rig.Host.ActivityCalls.Count;
        await rig.Status();
        await rig.Status();
        Assert.Equal((waits, pages), (rig.Asked(First), rig.Host.ActivityCalls.Count));
        Assert.Null(rig.View.ReadError);
    }

    /// <summary>The events of a run that is still going continue until the run ends.</summary>
    [Fact]
    public async Task A_running_run_shows_its_new_events_until_it_ends()
    {
        using var rig = new Rig(1);
        rig.View.Show = ActivityFilter.Runs;
        await rig.Status();
        var run = Assert.Single(rig.View.Runs);
        Assert.Equal(RunHistory.Running, run.Run!.Outcome);
        await run.ShowEvents!.ExecuteAsync();
        Assert.Same(run, rig.View.Detail);
        rig.Write(First, "inside");
        Assert.Equal(["inside"], rig.Files);
        Assert.Same(run, rig.View.Detail); // The details of the run stay open while its events come in.
        Assert.False(rig.View.Snapshot);
        rig.End(First, retired: false);
        rig.Write(First, "after");
        Assert.Equal(["inside"], rig.Files);
        Assert.True(rig.View.Snapshot);
        Assert.Null(rig.View.ReadError);
    }

    /// <summary>A click on a run whose host has just gone opens no details beside the empty list.</summary>
    [Fact]
    public async Task Events_of_a_run_open_no_details_without_the_host()
    {
        using var rig = new Rig(1);
        rig.View.Show = ActivityFilter.Runs;
        await rig.Status();
        var run = Assert.Single(rig.View.Runs);
        await rig.View.ApplyPairsAsync([], false);
        await run.ShowEvents!.ExecuteAsync();
        Assert.Null(rig.View.Detail);
    }

    /// <summary>A page read for a wait does not keep the reader from scrolling; its rows come after the return.</summary>
    [Fact]
    public async Task Scrolling_goes_before_a_page_that_is_read_for_a_wait()
    {
        using var rig = new Rig(1);
        for (int i = 0; i <= TestHost.PageSize; i++) rig.Write(First, $"row-{i}");
        await rig.Status();
        rig.HoldFirstGrowth();
        rig.Write(First, "new");
        Assert.False(rig.View.Reading);
        Assert.True(await rig.View.Scroll(ActivityRead.Older, 1));
        Assert.DoesNotContain("new", rig.Files);
        Assert.True(await rig.View.Scroll(ActivityRead.Newer, 1));
        Assert.Single(rig.Files, "new");
        Assert.Equal(TestHost.PageSize, rig.View.Runs.Count);
    }

    /// <summary>Idle, each running pair costs one wait and no page; one line in each pair costs one page each, one after the other.</summary>
    [Theory, InlineData(1), InlineData(5), InlineData(20)]
    public async Task Waits_and_pages_grow_only_with_the_running_pairs(int pairs)
    {
        // Several waits that are free at once go on together, which only a page thread keeps in order.
        Task run = Task.CompletedTask;
        wpf.Run(_ => run = Follow(pairs));
        await run;
    }

    private static async Task Follow(int pairs)
    {
        using var rig = new Rig(pairs);
        await rig.Status();
        await rig.Status();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(pairs, rig.Host.Watches.Count);
        Assert.Equal(pairs, rig.Host.Watches.Select(q => q.Log).Distinct().Count());
        Assert.All(rig.Host.Watches, q => Assert.False(q.FollowActivity));
        Assert.Equal(ActivityRead.Open, Assert.Single(rig.Host.ActivityCalls).Action);
        var release = rig.HoldFirstGrowth();
        foreach (var log in rig.State.Runs.Keys.ToArray()) rig.Write(log, log);
        release.SetResult();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(pairs, rig.Files.Length);
        Assert.Equal(pairs, rig.Growths.Length);
        Assert.Equal(pairs + 1, rig.Host.ActivityCalls.Count);
        Assert.Equal(2 * pairs, rig.Host.Watches.Count);
        Assert.Equal(1, rig.MostPagesAtOnce);
    }

    /// <summary>Running pairs with one log each, read through the shared Activity reader; a check can answer a wait or a page itself.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly ReleasedCommandHost commands;
        private int reading;
        internal readonly FakeHostState State = new();
        internal readonly TestHostProxy Host = new(TestHost.CreateHost());
        internal readonly RunsViewModel View;
        internal Func<Watch, Task<ApiResult>?> Answer = _ => null;
        internal Func<ActivityRequest, CancellationToken, Task<ApiResult>?> Page = (_, _) => null;

        internal Rig(int pairs)
        {
            var numbers = Enumerable.Range(1, pairs).Select(n => n.ToString("00")).ToArray();
            commands = new(numbers.Select(n => TestHost.Pair("pair-" + n, "Pair " + n, @"C:\Pair" + n, "/Pair" + n, TestHost.WorkAccountId)), State);
            foreach (var n in numbers) Start("pair-" + n, "log-" + n);
            Host.WatchHook = (q, ct) => Answer(q) ?? commands.Call(HostMethods.HostWatch, q, ct);
            Host.ActivityRequestHook = Read;
            View = new(new SynchronousDispatcher(), Host, new RecordingExternalActions());
        }

        internal int MostPagesAtOnce { get; private set; }
        internal string[] Files => View.Runs.Select(row => row.Line.Event.Path).Order(StringComparer.Ordinal).ToArray();
        internal ActivityRequest[] Growths => Host.ActivityCalls.Where(q => q.Growth?.End != null).ToArray();
        internal int Asked(string log) => Host.Watches.Count(q => q.Log == log);
        internal Task Status() => View.ApplyPairsAsync(commands.Pairs, true);
        internal void Start(string pair, string log) =>
            State.Runs[log] = new(log, pair, RunHistory.AutoSync, global::SyncShark.Core.Contracts.LogLine.Automatic, DateTime.Today);

        internal void Write(string log, string path)
        {
            State.Runs[log].Append(new(RunEventKind.Effect, "Upload", path, "", "Remote"));
            State.RaiseWritten();
        }

        internal void End(string log, bool retired = true)
        {
            State.Runs[log].End(RunHistory.Completed, DateTime.Today.AddMinutes(1));
            State.Runs[log].Retired = retired;
            State.RaiseWritten();
        }

        /// <summary>Holds the first page read for a wait until the result is set.</summary>
        internal TaskCompletionSource HoldFirstGrowth()
        {
            var release = new TaskCompletionSource();
            Page = (q, ct) => {
                if (q.Growth == null) return null;
                Page = (_, _) => null;
                return Held(q, ct);
            };
            return release;

            async Task<ApiResult> Held(ActivityRequest q, CancellationToken ct)
            {
                using var ended = ct.Register(() => release.TrySetCanceled(ct));
                await release.Task;
                return await commands.Call(HostMethods.For<ActivityRequest>(), q, ct);
            }
        }

        private async Task<ApiResult> Read(ActivityRequest q, CancellationToken ct)
        {
            MostPagesAtOnce = Math.Max(MostPagesAtOnce, ++reading);
            try { return await (Page(q, ct) ?? commands.Call(HostMethods.For<ActivityRequest>(), q, ct)); }
            finally { reading--; }
        }

        public void Dispose() => View.Dispose();
    }
}
