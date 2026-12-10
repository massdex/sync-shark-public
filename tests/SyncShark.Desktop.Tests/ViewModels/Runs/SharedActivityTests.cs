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
        var projection = new ActivityHistory<string>(current: true);
        var rows = new List<string>();
        void Add(RunHistory run, long sequence) { if (projection.Project(new(sequence, "p", "log", at, RunEvent.Parse(run.Line())), "Runs", (_, r) => r!.Outcome + ":" + RunLineText.Counts(r), r => rows.Remove(r)) is {} row) rows.Add(row); }
        Add(start, 1);
        Add(start with { Outcome = RunHistory.Completed, Uploads = 2 }, 2);
        Assert.Equal([RunHistory.Completed + ":" + "Uploads: 2 · Downloads: 0 · Deletions: 0 · Moves: 0 · Failed: 0"], rows);
        Assert.Null(projection.Project(new(3, "p", "log", at, new(RunEventKind.Effect, "Upload", "a.txt", "", "Remote")), "Runs", (_, _) => "row", _ => {}));
    }

    [Fact]
    public void Lines_order_newest_first_then_pair_log_and_sequence()
    {
        var at = DateTimeOffset.UnixEpoch;
        RunLine Line(long sequence, string pair, DateTimeOffset when) => new(sequence, pair, "log", when, new(RunEventKind.Effect, "Upload", "a", "", "Remote"));
        var rows = new List<RunLine>();
        foreach (var line in new[] { Line(1, "b", at), Line(2, "a", at), Line(3, "a", at.AddSeconds(1)), Line(1, "b", at) })
            line.InsertInto(rows, other => RunLine.Order(other, line), () => line);
        Assert.Equal([(3L, "a"), (2L, "a"), (1L, "b")], rows.Select(r => (r.Sequence, r.Pair!)));
    }

    [Fact]
    public void Filter_choices_or_within_a_section_and_and_between_sections()
    {
        var download = new RunEvent(RunEventKind.Effect, "Download", "a.txt", "", "Local");
        var folder = new RunEvent(RunEventKind.Effect, "CreateLocalFolder", "f", "", "Local");
        Assert.Contains(ActivityMatch.Operations, op => op.Key == "FilterDownload");
        Assert.True(ActivityMatch.Matches(download, new HashSet<string> { "FilterDownload", "FilterUpload" }, new HashSet<FileGroup>()));
        Assert.False(ActivityMatch.Matches(download, new HashSet<string> { "FilterDownload" }, new HashSet<FileGroup> { FileGroup.Images }));
        Assert.True(ActivityMatch.Matches(folder, new HashSet<string>(), new HashSet<FileGroup> { FileGroup.Folders }));
        Assert.Equal(("folder", (string?)null), (RunLineText.Icon(new(1, "p", "log", null, folder)), RunLineText.FileName(new(1, "p", "log", null, folder))));
        Assert.Equal("a.txt", RunLineText.Title(new(1, "p", "log", null, download), null));
    }
}
