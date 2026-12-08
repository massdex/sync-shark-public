using Massdex.SyncShark.Desktop.Host.Contracts;
using SyncShark.Cli.Shared;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>Projects one log, replacing each start with its self-contained end across read pages.</summary>
internal sealed class ActivityHistory(PairOption pair, bool current, ActivityChoices? choices = null)
{
    private readonly Dictionary<string,RunLineRowViewModel> starts = [];
    internal RunLineRowViewModel? Project(RunLine line, string show, Action<RunLineRowViewModel> remove)
    {
        if (choices?.Matches(line.Event) == false) return null;
        if (line.Event.Kind != RunEventKind.Stage)
            return show == "Runs" || show == "FileChanges" && (!line.IsPerFile || DesktopText.IsExplorerStatusFailure(line.Event)) ? null : new(line,pair);
        if (show == "FileChanges" || RunHistory.Read(line.Event) is not {} run) return null;
        bool start = run.Outcome == RunHistory.Running;
        if (!start && starts.Remove(run.Kind,out var prior)) remove(prior);
        var row = new RunLineRowViewModel(line,pair,start && !current ? run with { Outcome=RunHistory.Unexpected } : run);
        if (start) starts[run.Kind]=row;
        return row;
    }
}
