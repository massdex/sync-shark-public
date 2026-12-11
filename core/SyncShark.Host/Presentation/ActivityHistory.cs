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
    /// The row a line shows as under the <paramref name="show"/> choice, or null when it shows none; <paramref name="remove"/> takes back the
    /// start row a run's end replaces.
    /// </summary>
    public TRow? Project(RunLine line, string show, Func<RunLine, RunHistory?, TRow> row, Action<TRow> remove)
    {
        if (matches?.Invoke(line.Event) == false) return null;
        if (line.Event.Kind != RunEventKind.Stage)
            return show == ActivityFilter.Runs || show == ActivityFilter.FileChanges && (!line.IsPerFile || RunEventText.IsExplorerStatusFailure(line.Event)) ? null : row(line,null);
        if (show == ActivityFilter.FileChanges || RunHistory.Read(line.Event) is not {} run) return null;
        bool start = run.Outcome == RunHistory.Running;
        if (!start && starts.Remove(run.Kind,out var prior)) remove(prior);
        var shown = row(line,start && !current ? run with { Outcome=RunHistory.Unexpected } : run);
        if (start) starts[run.Kind]=shown;
        return shown;
    }
}
