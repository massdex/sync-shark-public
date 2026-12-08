using System.Threading.Tasks;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

public sealed partial class Main
{
    /// <summary>Lists the recorded runs by pair without starting a new sync.</summary>
    private async Task ShowActivity()
    {
        StartPage("Activity");
        var activity = page;
        foreach (var pair in await Rows<PairInfo>("pair.list", after => new PageFrom(after, DefinitionOnly: true))) {
            if (page != activity) return;
            Label(pair.Definition.Name);
            var runs = await Rows<RunInfo>("run.list", after => new RunList(pair.Definition.Id, after));
            if (page != activity) return;
            foreach (var run in runs) Button($"{run.CreationUtc.ToLocalTime():g} — {run.Log}{(run.Current ? " (current)" : "")}", () => {
                StartPage(pair.Definition.Name + " — Activity");
                Button("All runs", () => Run(ShowActivity));
                Run(() => ShowLines(new RunLines(pair.Definition.Id, run.Log, ShowFiles: true)));
            });
        }
    }

    private async Task ShowLines(RunLines request)
    {
        var activity = page;
        var lines = Value<LinePage>(await Call("run.lines", request));
        if (page != activity) return;
        foreach (var line in lines.Items) Label($"{line.At.ToLocalTime():g} {line.Event.What} {line.Event.Path} {line.Event.Detail} {line.Event.Outcome}");
        if (lines.Next is {} next) {
            global::Android.Widget.Button more = null;
            more = Button("More", () => { activity.RemoveView(more); Run(() => ShowLines(request with { After = next, End = lines.End ?? request.End })); });
        }
    }
}
