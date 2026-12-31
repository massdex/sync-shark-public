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

    /// <summary>A run names only the totals that are not zero, failures first; totals nobody has yet never read as zero.</summary>
    [Fact]
    public void Run_totals_leave_out_zeros_and_start_with_failures()
    {
        var run = new RunHistory(RunHistory.AutoSync, global::SyncShark.Core.Contracts.LogLine.Automatic, DateTimeOffset.UnixEpoch, RunHistory.Completed);
        Assert.Equal("No changes", RunLineText.Counts(run));
        Assert.Equal("5 failed, 1 uploaded, 2 downloaded, 3 deleted, 4 moved", RunLineText.Counts(run with { Uploads = 1, Downloads = 2, Deletions = 3, Moves = 4, Failed = 5 }));
        Assert.All(new[] { RunHistory.Running, RunHistory.Unexpected }, outcome => Assert.Equal("Not available yet", RunLineText.Counts(run with { Outcome = outcome })));
    }

    /// <summary>A row says how a run went: since when it watches, its totals when it completed, else its outcome; one without an end names no totals. A run that watches has the mark of a watch.</summary>
    [Theory]
    [InlineData(RunHistory.AutoSync, RunHistory.Running, "Watching since ", TrayState.Watching)]
    [InlineData(RunHistory.Repair, RunHistory.Running, "Running", TrayState.Working)]
    [InlineData(RunHistory.AutoSync, RunHistory.Unexpected, "Ended unexpectedly", TrayState.NeedsAttention)]
    [InlineData(RunHistory.Repair, RunHistory.Completed, "2 uploaded", TrayState.Watching)]
    [InlineData(RunHistory.AutoSync, RunHistory.Paused, "Stopped when sync was paused: 2 uploaded", TrayState.Paused)]
    public void A_run_row_says_only_what_is_known(string kind, string outcome, string expected, TrayState mark)
    {
        var run = new RunHistory(kind, global::SyncShark.Core.Contracts.LogLine.Automatic, DateTimeOffset.UnixEpoch, outcome, Uploads: 2);
        if (outcome == RunHistory.Running && kind == RunHistory.AutoSync) expected += RunLineText.LocalTime(run.Start);
        Assert.Equal((expected, mark), (RunLineText.Subtitle(Stage(1, run), run, "phone", "bin"), RunLineText.Mark(run)!.Value));
    }

    /// <summary>A failed item names its recorded reason, whatever follows it in the line, and has the sign of its file; other lines name none.</summary>
    [Theory]
    [InlineData("FailDropboxNoPermission", "Dropbox denied the change", "Dropbox did not allow changes to a.txt.")]
    [InlineData("FailLocalUnreadable", "Unreadable on this phone", "Could not read this item on this PC.")]
    [InlineData("FailNameForbidden\tother/name", "Invalid name", null)]
    [InlineData("DownloadIncomplete; IOException: lost", "Download incomplete", "The download of folder/a.txt was incomplete.")]
    [InlineData("denied", null, null)]
    [InlineData("", null, null)]
    public void A_failed_item_names_its_recorded_reason(string detail, string? words, string? sentence)
    {
        var item = new RunEvent(RunEventKind.Failed, "Upload", "folder/a.txt", detail, "Failed");
        var reason = RunEventText.Reason(item);
        Assert.Equal(words, RunEventText.ShortReason(reason?.ToString(), "phone"));
        if (sentence != null) Assert.Equal(sentence, RunEventText.Sentence(reason!.Value, item.Path));
        Assert.Equal("a.txt", RunLineText.FileName(new(1, "p", "log", null, item)));
        Assert.Null(RunLineText.FileName(new(1, "p", "log", null, item with { What = "RefuseRoot" })));
        Assert.Null(RunEventText.Reason(item with { Kind = RunEventKind.Effect, Outcome = "Remote" }));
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
        Assert.Equal([RunHistory.Completed + ":" + "2 uploaded"], rows.Select(t => t.Item2));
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

    /// <summary>Only a row that takes a place is completed: a line outside the period, one older than a full list and any line of a hidden list cost nothing.</summary>
    [Theory, InlineData(2, new long[] { 2, 3 }, 3), InlineData(0, new long[0], 0)]
    public void Only_a_row_that_is_kept_is_completed(int capacity, long[] kept, int completed)
    {
        var projection = new ActivityHistory<HistoryRow>(current: true); var rows = new List<HistoryRow>(); int readied = 0;
        foreach (var line in new[] { Effect(1, 10), Effect(2, 12), Effect(3, 11), Effect(4, -1), Effect(5, 9) })
            projection.Accept(line, ActivityFilter.AllActivity, Since, Until, rows, capacity, e => e.Line, (l, r) => new(l, r, "Pair A"), _ => { readied++; return true; });
        Assert.Equal(kept, rows.Select(e => e.Line.Sequence));
        Assert.Equal(completed, readied);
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
