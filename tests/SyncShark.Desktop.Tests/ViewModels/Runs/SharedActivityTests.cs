using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Runs;

/// <summary>The shared activity projection, order, filter meaning and run words as another client uses them, with its own row type.</summary>
public sealed class SharedActivityTests
{
    [Theory]
    [InlineData(ActivityFilter.FileChanges, false)]
    [InlineData(ActivityFilter.Runs, true)]
    [InlineData(ActivityFilter.AllActivity, true)]
    public void A_period_read_asks_for_whole_overlapping_runs_whenever_runs_show(string show, bool runs)
    {
        var since = DateTime.Today; var until = since.AddDays(1);
        var read = ActivityFilter.PeriodRead("p", "log", show, since, until);
        Assert.Equal((since.ToUniversalTime(), until.ToUniversalTime(), runs, true), (read.Since!.Value.UtcDateTime, read.Until!.Value.UtcDateTime, read.RunWindow, read.ShowFiles));
    }

    [Fact]
    public void A_run_end_replaces_its_start_across_pages_with_any_row_type()
    {
        var at = DateTimeOffset.UnixEpoch;
        var start = new RunHistory(RunHistory.Repair, global::SyncShark.Core.Contracts.LogLine.Automatic, at, RunHistory.Running);
        var projection = new ActivityHistory<Tuple<RunLine, string>>(current: true);
        var rows = new List<Tuple<RunLine, string>>();
        void Add(RunHistory run, long sequence) { if (projection.Project(new(sequence, "p", "log", at, RunEvent.Parse(run.Line())), "Runs", (l, r) => Tuple.Create(l, r!.Outcome + ":" + RunLineText.Counts(r)), rows, t => t.Item1, out _) is {} row) rows.Add(row); }
        Add(start, 1);
        Add(start with { Outcome = RunHistory.Completed, Uploads = 2 }, 2);
        Assert.Equal([RunHistory.Completed + ":" + "Uploads: 2 · Downloads: 0 · Deletions: 0 · Moves: 0 · Failed: 0"], rows.Select(t => t.Item2));
        Assert.Null(projection.Project(new(3, "p", "log", at, new(RunEventKind.Effect, "Upload", "a.txt", "", "Remote")), "Runs", (l, _) => Tuple.Create(l, "row"), [], t => t.Item1, out _));
    }

    [Fact]
    public void Lines_order_newest_first_then_pair_log_and_sequence()
    {
        var at = DateTimeOffset.UnixEpoch;
        RunLine Line(long sequence, string pair, DateTimeOffset when) => new(sequence, pair, "log", when, new(RunEventKind.Effect, "Upload", "a", "", "Remote"));
        var rows = new List<RunLine>();
        foreach (var line in new[] { Line(1, "b", at), Line(2, "a", at), Line(3, "a", at.AddSeconds(1)), Line(1, "b", at) })
            line.InsertInto(rows, other => other, RunLine.Order, line);
        Assert.Equal([(3L, "a"), (2L, "a"), (1L, "b")], rows.Select(r => (r.Sequence, r.Pair!)));
    }

    [Fact]
    public void Filter_choices_or_within_a_section_and_and_between_sections()
    {
        var download = new RunEvent(RunEventKind.Effect, "Download", "a.txt", "", "Local");
        var folder = new RunEvent(RunEventKind.Effect, "CreateLocalFolder", "f", "", "Local");
        Assert.Contains(ActivityMatch.Operations, op => op.Key == "FilterDownload");
        Assert.False(ActivityMatch.Matches(download with { Outcome="Failed" },new HashSet<string> { "FilterDownload" },new HashSet<FileGroup>()));
        Assert.True(ActivityMatch.Matches(download, new HashSet<string> { "FilterDownload", "FilterUpload" }, new HashSet<FileGroup>()));
        Assert.False(ActivityMatch.Matches(download, new HashSet<string> { "FilterDownload" }, new HashSet<FileGroup> { FileGroup.Images }));
        Assert.True(ActivityMatch.Matches(folder, new HashSet<string>(), new HashSet<FileGroup> { FileGroup.Folders }));
        Assert.Equal(("folder", (string?)null), (RunLineText.Icon(new(1, "p", "log", null, folder)), RunLineText.FileName(new(1, "p", "log", null, folder))));
        Assert.Equal("a.txt", RunLineText.Title(new(1, "p", "log", null, download), null));
    }

    private static readonly DateTime Since = DateTime.Today, Until = Since.AddDays(1);
    private static RunLine Effect(long sequence, double hours) => new(sequence, "p", "log", new DateTimeOffset(Since.AddHours(hours)), new(RunEventKind.Effect, "Upload", "a.txt", "", "Remote"));
    private static RunLine Stage(long sequence, RunHistory run) => new(sequence, "p", "log", run.Start, RunEvent.Parse(run.Line()));

    /// <summary>Desktop Home as it calls Accept keeps the newest completed rows up to the preview capacity, newest first.</summary>
    [Theory, InlineData(2, new long[] { 2, 3 }, 3), InlineData(0, new long[0], 0)]
    public void Home_keeps_its_newest_completed_rows_up_to_the_preview_capacity(int capacity, long[] kept, int completed)
    {
        var projection = new ActivityHistory<RunLineRowViewModel>(current: true);
        var rows = new List<RunLineRowViewModel>(); var link = new AsyncRelayCommand(_ => Task.CompletedTask); int readied = 0;
        foreach (var line in new[] { Effect(1, 10), Effect(2, 12), Effect(3, 11), Effect(4, -1), Effect(5, 9) })
            projection.Accept(line, ActivityFilter.AllActivity, Since, Until, rows, capacity, r => r.Line, (shown, run) => new(shown, new("p", "Pair A", false), run),
                row => { readied++; row.OpenPairCommand = link; return true; });
        Assert.Equal(kept, rows.Select(r => r.Line.Sequence));
        Assert.All(rows, r => Assert.Same(link, r.OpenPairCommand));
        Assert.Equal(completed, readied);
    }

    /// <summary>The tray as it calls Accept shows no rejected row, and each shown row is complete when the collection announces it.</summary>
    [Fact]
    public void Tray_shows_only_searched_rows_and_each_is_complete_when_announced()
    {
        var projection = new ActivityHistory<RunLineRowViewModel>(current: true);
        var history = new System.Collections.ObjectModel.ObservableCollection<RunLineRowViewModel>(); var link = new AsyncRelayCommand(_ => Task.CompletedTask);
        history.CollectionChanged += (_, e) => Assert.All(e.NewItems?.Cast<RunLineRowViewModel>() ?? [], r => Assert.Same(link, r.OpenPairCommand));
        foreach (var line in new[] { Effect(1, 10), Effect(2, 12), Effect(3, 11) })
            projection.Accept(line, ActivityFilter.AllActivity, Since, Until, history, 2, r => r.Line, (shown, run) => new(shown, new("p", "Pair A", false), run),
                row => { if (row.Line.Sequence == 2) return false; row.OpenPairCommand = link; return true; });
        Assert.Equal([3L, 1L], history.Select(r => r.Line.Sequence));
    }

    /// <summary>Android Home as it calls Accept keeps only file changes, with a run's start taken back by its end, newest capacity rows kept.</summary>
    [Fact]
    public void Android_home_keeps_its_newest_file_rows_and_no_runs()
    {
        var start = new RunHistory(RunHistory.Repair, global::SyncShark.Core.Contracts.LogLine.Automatic, new DateTimeOffset(Since.AddHours(8)), RunHistory.Running);
        var projection = new ActivityHistory<HistoryRow>(current: true); var preview = new List<HistoryRow>();
        foreach (var line in new[] { Stage(1, start), Effect(2, 9), Effect(3, 11), Stage(4, start with { Outcome = RunHistory.Completed }), Effect(5, 10) })
            projection.Accept(line, ActivityFilter.FileChanges, Since, Until, preview, 2, e => e.Line, (l, r) => new(l, r, "Pair A"), _ => true);
        Assert.Equal([3L, 5L], preview.Select(e => e.Line.Sequence));
    }

    /// <summary>A run's end replaces its shown start in the kept rows, as on Desktop Home and the tray with runs shown.</summary>
    [Fact]
    public void A_kept_run_start_is_replaced_by_its_end()
    {
        var start = new RunHistory(RunHistory.Repair, global::SyncShark.Core.Contracts.LogLine.Automatic, new DateTimeOffset(Since.AddHours(8)), RunHistory.Running);
        var projection = new ActivityHistory<HistoryRow>(current: true); var rows = new List<HistoryRow>();
        foreach (var line in new[] { Stage(1, start), Effect(2, 9), Stage(3, start with { Outcome = RunHistory.Completed }) })
            projection.Accept(line, ActivityFilter.AllActivity, Since, Until, rows, 5, e => e.Line, (l, r) => new(l, r, "Pair A"), _ => true);
        Assert.Equal([(2L, (string?)null), (3L, RunHistory.Completed)], rows.Select(e => (e.Line.Sequence, e.Run?.Outcome)));
    }

    /// <summary>Admitting a newest line into a full list allocates only the row it creates, measured against creating the same rows alone.</summary>
    [Fact]
    public void Admitting_a_newest_line_into_a_full_list_allocates_only_its_row()
    {
        var lines = Enumerable.Range(0, 200).Select(i => Effect(i, i * 0.1)).ToArray();
        Func<RunLine, RunHistory?, HistoryRow> create = (l, r) => new(l, r, "Pair A"); Func<HistoryRow, bool> ready = _ => true;
        long Admit() {
            var projection = new ActivityHistory<HistoryRow>(current: true); var rows = new List<HistoryRow>(11);
            long before = GC.GetAllocatedBytesForCurrentThread();
            foreach (var line in lines) projection.Accept(line, ActivityFilter.FileChanges, Since, Until, rows, 10, e => e.Line, create, ready);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        long Create() {
            long before = GC.GetAllocatedBytesForCurrentThread();
            foreach (var line in lines) create(line, null);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Admit(); Create();
        Assert.Equal(Create(), Admit());
    }
}
