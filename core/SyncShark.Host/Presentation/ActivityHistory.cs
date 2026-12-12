using SyncShark.Cli.Shared;

namespace SyncShark.Host.Presentation;

/// <summary>
/// Projects one log, replacing each start with its self-contained end across read pages. <c>current</c> says whether the log is still
/// being written: a start without its end in a finished log ended unexpectedly. <c>matches</c> is the filter's choice test.
/// </summary>
public sealed class ActivityHistory<TRow>(bool current, Func<RunEvent, bool>? matches = null) where TRow : class
{
    private readonly Dictionary<string,TRow> starts = [];

    /// <summary>
    /// Projects <paramref name="line"/> and inserts its row in list order into <paramref name="rows"/>, which holds at most <paramref name="capacity"/>
    /// rows, when the row belongs to the period [<paramref name="since"/>, <paramref name="until"/>) and <paramref name="ready"/> accepts it.
    /// <paramref name="ready"/> runs only for a row that will be inserted, before it is, so it can complete the row before it is shown.
    /// </summary>
    public void Accept(RunLine line, string show, DateTime since, DateTime until, IList<TRow> rows, int capacity,
        Func<TRow, RunLine> lineOf, Func<RunLine, RunHistory?, TRow> row, Func<TRow, bool> ready)
    {
        var shown = Project(line, show, row, rows, out var run);
        if (shown == null || !ActivityFilter.InPeriod(line, run, since, until)) return;
        // A full list takes only a line ordered before its last row; a list with no capacity takes none.
        if (rows.Count >= capacity && (rows.Count == 0 || RunLine.Order(line, lineOf(rows[^1])) >= 0) || !ready(shown)) return;
        line.InsertInto(rows, lineOf, RunLine.Order, shown);
        if (rows.Count > capacity) rows.RemoveAt(rows.Count - 1);
    }

    /// <summary>
    /// The row a line shows as under the <paramref name="show"/> choice, or null when it shows none, and the run it shows; a run's end takes the
    /// start row it replaces out of <paramref name="rows"/>.
    /// </summary>
    public TRow? Project(RunLine line, string show, Func<RunLine, RunHistory?, TRow> row, ICollection<TRow> rows, out RunHistory? shownRun)
    {
        shownRun = null;
        if (matches?.Invoke(line.Event) == false) return null;
        if (line.Event.Kind != RunEventKind.Stage)
            return show == ActivityFilter.Runs || show == ActivityFilter.FileChanges && (!line.IsPerFile || RunEventText.IsExplorerStatusFailure(line.Event)) ? null : row(line,null);
        if (show == ActivityFilter.FileChanges || RunHistory.Read(line.Event) is not {} run) return null;
        bool start = run.Outcome == RunHistory.Running;
        if (!start && starts.Remove(run.Kind,out var prior)) rows.Remove(prior);
        shownRun = start && !current ? run with { Outcome=RunHistory.Unexpected } : run;
        var shown = row(line,shownRun);
        if (start) starts[run.Kind]=shown;
        return shown;
    }
}
