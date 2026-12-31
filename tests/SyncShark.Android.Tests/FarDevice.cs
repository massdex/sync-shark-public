using System.Text.Json;
using System.Text.Json.Serialization;
using Android.App;
using Android.Views;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>One follow that the app asked for: how to report an arrival to it, and how to end it.</summary>
internal sealed record Followed(DeviceFollow Asked, CancellationToken Token, Func<JsonElement, Task> Tell, TaskCompletionSource<ApiResult> End);

/// <summary>The living Main with every request about another device answered and recorded here: no account and no Dropbox is reached. The first pair of the device has the ID of a pair of this phone.</summary>
internal sealed class FarDevice
{
    internal const string Account = "account-one", Second = "far-second", Third = "far-third", Log = "far-log", Leaf = "far.txt", Word = "workstation", Bin = "far bin";
    internal readonly Instrumentation Runner;
    internal readonly DeviceInfo Desk, Twin;
    internal readonly string First;
    internal readonly List<ActivityRequest> Reads = [];
    internal readonly List<RunList> Lists = [];
    internal readonly List<RunLines> Lines = [];
    internal readonly List<Followed> Follows = [];
    internal int Listed;
    /// <summary>Of each pair, how many uploads its log holds.</summary>
    internal int Uploads = 1;
    /// <summary>How many pieces of its history a report counts. A case that brings more history counts it up; without that only what differs in the report is new.</summary>
    internal long Pieces = 1;
    /// <summary>How the list of a pair's logs is answered; null for whole.</summary>
    internal Func<RunList, ApiResult?> Refuse = _ => null;
    /// <summary>A read of Home or Activity answers once this has ended.</summary>
    internal TaskCompletionSource? Held;
    /// <summary>What every pair of the device has of today, and, if anything, of yesterday.</summary>
    internal string Newest = Leaf;
    internal string? Earlier;
    /// <summary>What every pair has below the first window of Activity, if anything.</summary>
    internal string? Older;
    /// <summary>Whether a read of Activity fails.</summary>
    internal bool Unread;
    /// <summary>The run that every row is, in place of a file.</summary>
    internal RunHistory? Ran;
    internal bool Empty;
    internal Main Main { get; private set; }
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly Main first;
    private readonly ScreenHost host;
    private readonly Call real;

    internal FarDevice(Instrumentation runner, Main main)
    {
        (Runner, Main, first, host) = (runner, main, main, main.Host);
        First = main.Pairs[0].Definition.Id;
        Desk = new(Account, "f00d0000000000000000000000000003", "Desk", new Dictionary<string, string> { [First] = "Far pair", [Second] = "Second pair", [Third] = "Third pair" }, Word, Bin);
        Twin = Desk with { Id = "0123456789abcdef0123456789abcdef" };
        real = History.memory.Request;
        Do(Attach);
    }
    /// <summary>The way of the app to the host before the stand-in, with what it refuses.</summary>
    internal ScreenHost Real => host;
    internal HistoryPage History => (HistoryPage)typeof(Main).GetField("history", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(Main)!;
    internal ShownDevice Viewed => (ShownDevice)typeof(Main).GetField("viewed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(Main)!;
    private void Attach()
    {
        History.memory.Request = Answer;
        ScreensTests.Reach(Main, new ScreenHost(Main.Token, Answer));
    }
    /// <summary>Turns the phone and answers for the new Main too, before it has a status and so before it can ask. With <paramref name="ended"/> the device is gone from the app's memory in between, as when Android ends the app and only what it saved comes back. <paramref name="by"/> is what makes Android build the new Main in place of a turn.</summary>
    internal async Task Turn(bool ended = false, Func<Task>? by = null)
    {
        var app = Main.Application!;
        using var starts = new Starts(next => { Main = next; Attach(); }, () => { if (ended) Viewed.Choose(null); });
        Do(() => app.RegisterActivityLifecycleCallbacks(starts));
        try { await UiWait.Opened<Main>(Runner, by ?? (() => { Do(Main.Recreate); return Task.CompletedTask; })); await Until(() => Main.Snapshot.Items != null, "the first status after the turn"); }
        finally { Do(() => app.UnregisterActivityLifecycleCallbacks(starts)); }
    }
    private sealed class Starts(Action<Main> started, Action destroyed) : Java.Lang.Object, Application.IActivityLifecycleCallbacks
    {
        public void OnActivityStarted(Activity activity) { if (activity is Main next) started(next); }
        public void OnActivityCreated(Activity activity, global::Android.OS.Bundle? savedInstanceState) { }
        public void OnActivityResumed(Activity activity) { }
        public void OnActivityPaused(Activity activity) { }
        public void OnActivityStopped(Activity activity) { }
        public void OnActivitySaveInstanceState(Activity activity, global::Android.OS.Bundle outState) { }
        public void OnActivityDestroyed(Activity activity) { if (activity is Main) destroyed(); }
    }
    internal void Do(Action work) => Runner.RunOnMainSync(work);
    internal Task Until(Func<bool> ready, string step) => UiWait.Rendered(Runner, Main, ready, step);
    internal void Tab(int id) => Do(() => Main.Navigation.SelectedItemId = id);

    private Task<ApiResult> Answer(string method, object input, CancellationToken token, Func<JsonElement, Task>? told)
    {
        switch (input)
        {
            case DeviceList: Listed++; return Task.FromResult(new ApiResult(ApiResult.Ok, new[] { Desk, Twin }));
            case DeviceFollow follow:
                var end = new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                Follows.Add(new(follow, token, told!, end));
                return end.Task.WaitAsync(token);
            case RunList { Device: not null } list:
                Lists.Add(list);
                return After(Refuse(list) ?? new(ApiResult.Ok, Logs), token);
            case RunLines { Device: not null } lines:
                Lines.Add(lines);
                return Task.FromResult(new ApiResult(ApiResult.Ok, new LinePage([.. Enumerable.Range(0, Uploads).Select(i => new LogLineInfo(DateTimeOffset.Now, Upload(i + Newest)))], Uploads, null)));
            case ActivityRequest { Device: not null } read:
                Reads.Add(read);
                var rows = Rows(read);
                var next = Older == null ? read with { Positions = [], Anchor = [] } : read with { Action = ActivityRead.Older, Prefix = null, Positions = [.. Desk.Pairs.Keys.Select(id => new HistoryPosition(id, Log, 3, 0, 3))],
                    Anchor = [.. rows.Select(row => new HistoryKey(row.Line.Pair!, Log, row.Line.RecordStart!.Value, row.Line.RecordEnd!.Value))] };
                return After(Unread ? new(ApiResult.NotReady) : new(ApiResult.Ok, new ActivityPage(rows, next, Older != null && read.Action != ActivityRead.Older)), token);
            case ActivityRequest: return real(method, input, token, told!);
            default: return host.Request(method, input, told);
        }
    }
    // The rows of the asked pair, or of every pair, that lie in the asked days.
    private HistoryRow[] Rows(ActivityRequest asked)
    {
        if (Empty) return [];
        var now = DateTimeOffset.Now;
        bool below = asked.Action == ActivityRead.Older;
        return [.. new[] { (Leaf: below ? Older : Newest, At: now, Place: below ? 3 : 1), (Leaf: Earlier, At: now.AddDays(-1), Place: 2) }
            .Where(day => day.Leaf != null && day.At.LocalDateTime >= asked.Query.Since && day.At.LocalDateTime < asked.Query.Until)
            .SelectMany(day => Desk.Pairs.Where(pair => asked.Pair == null || asked.Pair == pair.Key).Select(pair => new HistoryRow(
                new RunLine(day.Place, pair.Key, Log, day.At, Ran != null ? new(RunEventKind.Stage, "", "", "", "") : new(RunEventKind.Effect, nameof(Op.DeleteLocal), day.Leaf!, "", nameof(Side.Local))) { RecordStart = day.Place - 1, RecordEnd = day.Place }, Ran, pair.Value)))];
    }
    internal static readonly Page<RunInfo> Logs = new([new(Log, default, false)], null);
    private static RunEvent Upload(string path) => new(RunEventKind.Effect, nameof(Op.Upload), path, "", nameof(Side.Remote));
    private async Task<ApiResult> After(ApiResult answer, CancellationToken token)
    {
        if (Held is { } held) await held.Task.WaitAsync(token);
        return answer;
    }

    internal static DevicePair Pair(string id, long total = 0, params DeviceNotice[] first) => new(id, "Photos", "Pictures", false, total != 0, total, first);
    /// <summary>The report of the three pairs, all at rest.</summary>
    internal DeviceActivity Report(params DevicePair[] pairs) => new(Desk, DateTimeOffset.UnixEpoch, pairs.Length != 0 ? pairs : [Pair(First), Pair(Second), Pair(Third)], DateTimeOffset.UnixEpoch, History: Pieces);
    /// <summary>Reports an arrival from a worker thread, as the host does; it ends when the app has taken it.</summary>
    internal Task Arrive(DeviceActivity? news = null, TextKey? problem = null)
    {
        var told = news ?? Report();
        if (problem != null) told = told with { Device = told.Device with { Problem = problem } };
        var follow = Follows[^1];
        return StageLimit.Run("the page takes an arrival", token => Task.Run(() => follow.Tell(JsonSerializer.SerializeToElement(told, Wire)), token).WaitAsync(token));
    }

    internal bool Shows(string text) => UiWait.Tree(Main.Page).OfType<TextView>().Any(v => v.IsShown && v.Text == text);
    internal string Texts => string.Join(" | ", UiWait.Tree(Main.Page).OfType<TextView>().Where(v => v.IsShown).Select(v => v.Text));
    internal string Message => Main.FindViewById<TextView>(Resource.Id.screen_message) is { IsShown: true } said ? said.Text! : "";
    internal TextView? UploadCount => Main.Page.FindViewById(Resource.Id.home_uploads_row) is { } row ? ListRow.Trailing(row).GetChildAt(0) as TextView : null;
    internal static IEnumerable<View> Windows => WindowInspector.GlobalWindowViews.Where(root => root.IsShown).SelectMany(UiWait.Tree);
    /// <summary>Whether the window in front has an entry or button with this label.</summary>
    internal static bool Offers(string label) => Windows.OfType<TextView>().Any(v => v.HasWindowFocus && v.Text == label);
    /// <summary>Taps the entry or button with this label in the window in front.</summary>
    internal void Tap(string label) => Do(() => {
        View entry = Windows.OfType<TextView>().Last(v => v.HasWindowFocus && v.Text == label);
        while (!entry.Clickable) entry = (View)entry.Parent!;
        Check.Require(entry.PerformClick(), label);
    });
    /// <summary>Every follow so far, for a failure to name.</summary>
    internal string Asked => string.Join(" | ", Follows.Select(f => f.Asked));

    /// <summary>Shows this phone on a page.</summary>
    internal Task Here(int tab)
    {
        Tab(tab);
        return Until(() => Main.Snapshot.Items != null && Main.HasWindowFocus, "the page of this phone");
    }
    /// <summary>Shows the device on a page, with its report.</summary>
    internal async Task Open(int tab, DeviceActivity? news = null)
    {
        await Here(tab);
        Do(() => Main.Choose(Desk));
        await Arrive(news);
    }
    /// <summary>Sets back what the case changed.</summary>
    internal void End() => Do(() => {
        Held?.TrySetResult();
        Main.CurrentNotices?.overlay.Dismiss();
        Main.Choose(null);
        Viewed.Untold = null;
        History.memory.Request = real;
        if (Main == first) ScreensTests.Reach(Main, host); // A new Main has a way of its own.
        else ScreensTests.Reach(Main, new ScreenHost(Main.Token) { ReadOnly = () => Main.Away != null });
        Main.Navigation.SelectedItemId = Resource.Id.tab_activity;
        History.Target(null, null, false);
        History.Clear();
        Main.Navigation.SelectedItemId = Resource.Id.tab_home;
        Main.Message(null);
    });
}
