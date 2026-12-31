using System.ComponentModel;
using System.Reflection;
using Android.App;
using Android.Content.Res;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using Orientation = Android.Widget.Orientation;

namespace SyncShark.Android.Tests;

/// <summary>The group Recovery Bin of Settings with a stand-in for the host's answers about the bin. No status comes by itself meanwhile, so that every request has a cause that the case knows.</summary>
internal sealed class SettingsBinTests
{
    private static readonly EmptyBin Preview = new(true), Recount = new(true, true), Emptying = new(false);
    private const string Unreadable = "bin cannot be measured", Loading = "Loading…";
    private readonly Instrumentation runner;
    private readonly Main main;
    private readonly List<EmptyBin> asked = [];
    private long bytes = 1_000_000_000;
    // The failures that the stand-in answers with, and what holds an answer that was made already.
    private Func<ApiResult>? unread, refused;
    private TaskCompletionSource? held;

    private SettingsBinTests(Instrumentation runner, Main main) => (this.runner, this.main) = (runner, main);

    internal static async Task Run(Instrumentation runner, Main main)
    {
        await UiWait.Rendered(runner, main, () => main.Snapshot.Items != null && SyncService.Status.Items != null, "the pairs before the bin");
        var real = main.Host;
        foreach (var part in new Func<SettingsBinTests, Task>[] { SizeByItself, LateAnswer, EmptyingLeavesSomething, FailedCount, NoService, LeftPage, LargeText })
        {
            var bin = new SettingsBinTests(runner, main);
            try
            {
                bin.Do(() =>
                {
                    SyncService.Status.Stop();
                    ScreensTests.Reach(main, new ScreenHost(main.Token, (method, input, _, progress) => input is EmptyBin request ? bin.Answer(request) : real.Request(method, input, progress)));
                });
                await part(bin);
            }
            finally
            {
                bin.Do(() =>
                {
                    bin.held?.TrySetResult();
                    ScreensTests.Reach(main, real);
                    main.Navigation.SelectedItemId = Resource.Id.tab_home;
                    main.Message(null);
                    SyncService.Status.Refresh();
                });
            }
        }
    }

    // The answer is what holds when it is asked for, however late it arrives.
    private async Task<ApiResult> Answer(EmptyBin request)
    {
        asked.Add(request);
        var hold = held;
        var failure = request.Preview ? unread : refused;
        if (!request.Preview && failure == null) bytes = 0;
        var known = bytes;
        if (hold != null) await hold.Task;
        return failure?.Invoke() ?? new(ApiResult.Ok, request.Preview ? new[] { new PrivateBinSize(ResourceNames.RootBinFolder, known) } : null);
    }

    private void Do(Action work) => runner.RunOnMainSync(work);
    private Task Until(Func<bool> ready, string step) => UiWait.Rendered(runner, main, ready, step);
    private void Open() => Do(() => main.Navigation.SelectedItemId = Resource.Id.tab_settings);
    private View Row(ClientKey title) => UiWait.Tree(main.Page).Single(v => v.Clickable && v.FindViewById<TextView>(Resource.Id.row_title)?.Text == ClientText.Get(title));
    private string? Size => Row(ClientKey.FilesSize).FindViewById<TextView>(Resource.Id.row_detail)!.Text;
    private Task Shows(string step, params string[] lines) => Until(() => Size == string.Join(System.Environment.NewLine, lines), step);
    private void Refresh() => Do(() => Check.Require(Row(ClientKey.FilesSize) is { Enabled: true } row && row.PerformClick(), "The size cannot be counted again"));
    // Every screen and the bin hear of a status, as when the host has news.
    private static void Status() => Changed(null);
    private static Action<Exception?> Changed => (Action<Exception?>)typeof(SyncStatus).GetField("Changed", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(SyncService.Status)!;
    private void Hold() => held = new();
    private void Release() => Do(() => { var hold = held!; held = null; hold.SetResult(); });
    private void Asked(string step, params EmptyBin[] wanted) => Do(() => Check.Require(asked.SequenceEqual(wanted), step + ": " + string.Join(" | ", asked)));

    // Presses Empty Bin and answers its question, before which nothing may be emptied.
    private async Task Empty(int answer)
    {
        int before = 0;
        await Until(() => main.HasWindowFocus, "Settings in front");
        Do(() =>
        {
            before = asked.Count(request => !request.Preview);
            Check.Require(UiWait.Tree(main.Page).OfType<Button>().Single(b => b.Text == "Empty Bin") is { Enabled: true } button && button.PerformClick(), "Empty Bin cannot be used");
        });
        await Until(() => !main.HasWindowFocus, "the question before emptying");
        Do(() =>
        {
            Check.Require(asked.Count(request => !request.Preview) == before, "The bin was emptied before the answer");
            ScreensTests.ClickDialog(answer);
        });
        await Until(() => main.HasWindowFocus, "the answered question closes");
    }

    /// <summary>The size stands there without a tap, a new status brings the new one without a count, and only Refresh counts, with the old size beside the loader. Red when the page waits for a tap, when a status counts, and when one tap counts twice.</summary>
    private static async Task SizeByItself(SettingsBinTests bin)
    {
        bin.Open();
        await bin.Shows("the size without a tap", "1 GB");
        bin.Do(() => Check.Require(UiWait.Tree(bin.main.Page).OfType<TextView>().Any(v => v.Text == "Recovery Bin"), "The group has another title"));
        bin.bytes = 2_000_000_000;
        bin.Do(Status);
        await bin.Shows("the size after a status", "2 GB");
        bin.Asked("The page and one status", Preview, Preview);
        bin.bytes = 3_000_000_000;
        bin.Hold();
        var presses = FilesPageTests.Presses();
        bin.Refresh();
        await bin.Shows("the old size while the bin is counted", "2 GB", Loading);
        bin.Do(() => Check.Require(!bin.Row(ClientKey.FilesSize).Enabled, "A count can be asked for while one runs"));
        bin.Release();
        await bin.Shows("the counted size", "3 GB");
        bin.Asked("One tap", Preview, Preview, Recount);
        Check.Require(presses().SequenceEqual([FilesPageTests.Press(nameof(EmptyBin.Recount))]), "One tap is in the log as " + string.Join(", ", presses()));
    }

    /// <summary>An answer that comes late does not replace a newer one: what is asked meanwhile waits for it, three statuses share one read, and five taps with ten statuses are one count. Red when a read starts beside one that runs, and when Refresh can be used again before its count has ended.</summary>
    private static async Task LateAnswer(SettingsBinTests bin)
    {
        bin.Hold();
        bin.Open();
        await bin.Shows("no size yet", Loading);
        bin.bytes = 2_000_000_000;
        bin.Do(() => { for (int i = 0; i < 3; i++) Status(); });
        bin.Asked("Statuses during the first read", Preview);
        bin.Release();
        await bin.Shows("the newest size", "2 GB");
        bin.Asked("Statuses after the first read", Preview, Preview);
        bin.Hold();
        bin.Do(Status);
        bin.bytes = 3_000_000_000;
        var presses = FilesPageTests.Presses();
        bin.Do(() =>
        {
            var row = bin.Row(ClientKey.FilesSize);
            for (int i = 0; i < 5; i++) if (row.Enabled) row.PerformClick(); // A finger cannot press a row that is switched off.
            for (int i = 0; i < 10; i++) Status();
            Check.Require(!row.Enabled, "Refresh can be used before its count has ended");
        });
        bin.Asked("Taps and statuses during a read", Preview, Preview, Preview);
        bin.Release();
        await bin.Shows("the count after the late answer", "3 GB");
        bin.Asked("Taps and statuses after a read", Preview, Preview, Preview, Recount);
        Check.Require(presses().SequenceEqual([FilesPageTests.Press(nameof(EmptyBin.Recount))]), "Five taps are in the log as " + string.Join(", ", presses()));
    }

    /// <summary>Only a confirmed question empties, once. What could not be deleted stays told after a status and a count, until the next emptying; that the end is not known goes with the next size, not with a read that fails. Red when a size takes the first sentence away or leaves the second.</summary>
    private static async Task EmptyingLeavesSomething(SettingsBinTests bin)
    {
        const int yes = global::Android.Resource.Id.Button1, no = global::Android.Resource.Id.Button2;
        const string left = "bin is in use";
        bin.Open();
        await bin.Shows("the size", "1 GB");
        await bin.Empty(no);
        bin.Asked("Cancel", Preview);
        foreach (var (failure, said) in new[] { (new ApiResult(ApiResult.Failed, Reason: left), left), (new ApiResult(ApiResult.Unknown), ClientText.Get(ClientKey.ResultUnknown)) })
        {
            string[] Left(string size) => failure.Status == ApiResult.Failed ? [size, said] : [size];
            bin.refused = () => failure;
            bin.unread = () => new(ApiResult.Unavailable, Reason: Unreadable);
            bin.asked.Clear();
            await bin.Empty(yes);
            await bin.Shows("what an emptying left, before the next size", "1 GB", said, Unreadable);
            bin.Asked("An emptying and the size after it", Emptying, Preview);
            bin.unread = null;
            bin.bytes = 2_000_000_000;
            bin.Do(Status);
            await bin.Shows("what was left after a status", Left("2 GB"));
            bin.bytes = 1_000_000_000;
            bin.Refresh();
            await bin.Shows("what was left after a count", Left("1 GB"));
        }
        bin.refused = null;
        bin.asked.Clear();
        bin.Hold();
        await bin.Empty(yes);
        await bin.Shows("while the bin is emptied", "1 GB", Loading);
        bin.Do(() => Check.Require(!UiWait.Tree(bin.main.Page).OfType<Button>().Single(b => b.Text == "Empty Bin").Enabled, "The bin can be emptied twice at once"));
        bin.Release();
        await bin.Shows("the emptied bin", "0 B");
        bin.Asked("One yes", Emptying, Preview);
    }

    /// <summary>A count that failed is told in the group and not repeated by a status, only by Refresh, and a size that was known stays beside it. Red when each status counts again, and when the failure takes the size away.</summary>
    private static async Task FailedCount(SettingsBinTests bin)
    {
        bin.unread = () => new(ApiResult.Failed, Reason: Unreadable);
        bin.Open();
        await bin.Shows("the failed count", Unreadable);
        bin.Do(() => { for (int i = 0; i < 3; i++) Status(); });
        UiWait.Rest(bin.runner);
        bin.Asked("Statuses after a failed count", Preview);
        bin.unread = null;
        bin.Refresh();
        await bin.Shows("the size after Refresh", "1 GB");
        bin.Asked("Refresh after a failed count", Preview, Recount);
        bin.unread = () => new(ApiResult.Failed, Reason: Unreadable);
        bin.Refresh();
        await bin.Shows("the known size beside the failed count", "1 GB", Unreadable);
        bin.Do(Status);
        UiWait.Rest(bin.runner);
        bin.Asked("A status after a failed count with a size", Preview, Recount, Recount);
    }

    /// <summary>Without the service the group says so and keeps its last size; the first status of the service that is back brings the size and takes the sentence away, also the one of an emptying that was not carried out. A host that stops during a count ends nothing else. Red when either failure ends the app or stays for good.</summary>
    private static async Task NoService(SettingsBinTests bin)
    {
        foreach (var gone in new Func<ApiResult>[] { () => throw new WarningException(Unreadable), () => throw new System.OperationCanceledException() })
        {
            bin.unread = bin.refused = gone;
            bin.Open();
            await Says(size => size.Length != 0 && size != Loading, "why there is no size");
            await bin.Empty(global::Android.Resource.Id.Button1);
            await Says(size => size.Split(System.Environment.NewLine) is [var refusal, var failure] && refusal == failure, "the emptying and the read without the service");
            bin.unread = bin.refused = null;
            bin.Do(Status);
            await bin.Shows("the size of the service that is back", "1 GB");
            Check.Require(bin.asked.Count(request => !request.Preview) == 1, "The emptying was sent again");
            bin.asked.Clear();
            bin.Do(() => bin.main.Navigation.SelectedItemId = Resource.Id.tab_home);
        }

        Task Says(Func<string, bool> ready, string step) => bin.Until(() => ready(bin.Size ?? ""), step);
    }

    /// <summary>A page that is left takes no answer and asks nothing more. Red when it still hears each status, or writes a late answer.</summary>
    private static async Task LeftPage(SettingsBinTests bin)
    {
        static int Heard() => Changed.GetInvocationList().Count(hears => (hears.Method.DeclaringType!.DeclaringType ?? hears.Method.DeclaringType) == typeof(SettingsBin));
        bin.Open();
        await bin.Shows("the size", "1 GB");
        TextView line = null!;
        bin.bytes = 2_000_000_000;
        bin.Hold();
        bin.Do(() =>
        {
            line = bin.Row(ClientKey.FilesSize).FindViewById<TextView>(Resource.Id.row_detail)!;
            Status();
            Status();
            Check.Require(Heard() == 1, "Bins that hear a status while Settings is shown: " + Heard());
            bin.main.Navigation.SelectedItemId = Resource.Id.tab_home;
            Check.Require(Heard() == 0, "A page that was left still hears each status");
        });
        bin.Release();
        bin.Do(Status);
        UiWait.Rest(bin.runner);
        bin.Asked("A page that was left", Preview, Preview);
        bin.Do(() => Check.Require(line.Text == "1 GB", "The page that was left shows " + line.Text));
        bin.Open();
        await bin.Shows("the size of the page that is shown again", "2 GB");
    }

    /// <summary>At text size 1.5 on a narrow phone the group shows all its words, also with a failure below the size. Red when a text is held to one line.</summary>
    private static async Task LargeText(SettingsBinTests bin)
    {
        var config = new Configuration(bin.main.Resources!.Configuration) { FontScale = 1.5f };
        using var context = new ContextThemeWrapper(bin.main.CreateConfigurationContext(config), Resource.Style.ShellTheme);
        using var end = new CancellationTokenSource();
        LinearLayout card = null!;
        bin.unread = () => new(ApiResult.Unknown);
        TextView[] Words() => UiWait.Tree(card).OfType<TextView>().Where(v => v.Visibility == ViewStates.Visible && !string.IsNullOrEmpty(v.Text)).ToArray();
        try
        {
            bin.Do(() =>
            {
                card = new LinearLayout(context) { Orientation = Orientation.Vertical };
                new SettingsBin(bin.main, card, ClientText.Get(ClientKey.RecoveryBinTitle), end.Token).Show();
            });
            await bin.Until(() => Words() is [_, _, var days, _, var limit, _, var size, var failure, var empty] &&
                days.Text == ClientText.Get(ClientKey.KeepFilesFor) && limit.Text == ClientText.Get(ClientKey.MaximumSize) &&
                size.Text == ClientText.Get(ClientKey.FilesSize) && failure.Text == ClientText.Get(ClientKey.ResultUnknown) &&
                empty.Text == ClientText.Get(ClientKey.EmptyBinNow), "every text of the group");
            bin.Do(() =>
            {
                int width = (int)(360 * context.Resources!.DisplayMetrics!.Density);
                card.Measure(View.MeasureSpec.MakeMeasureSpec(width, MeasureSpecMode.Exactly), View.MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified));
                card.Layout(0, 0, width, card.MeasuredHeight);
                var cut = Words().Where(v => !VisualHome.Fits(v)).Select(v => v.Text).ToArray();
                Check.Require(cut.Length == 0, "Cut off in the bin: " + string.Join(" | ", cut));
            });
        }
        finally { bin.Do(end.Cancel); }
    }
}
