using System.Threading.Tasks;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

internal sealed class ActivityScreen(HistoryActivity ui)
{
    /// <summary>Lists the recorded runs by pair without starting a new sync.</summary>
    internal async Task Show()
    {
        ui.StartPage(ui.GetString(Resource.String.activity));
        var activity = ui.Page;
        foreach (var pair in await ui.Host.Rows<PairInfo>("pair.list", after => new PageFrom(after, DefinitionOnly: true))) {
            if (ui.Page != activity) return;
            ui.Label(pair.Definition.Name);
            var runs = await ui.Host.Rows<RunInfo>("run.list", after => new RunList(pair.Definition.Id, after));
            if (ui.Page != activity) return;
            foreach (var run in runs) ui.Button(string.Format(ui.GetString(Resource.String.run_row), run.CreationUtc.ToLocalTime(), run.Log, run.Current ? ui.GetString(Resource.String.current_run_suffix) : string.Empty), () => {
                using var intent = new global::Android.Content.Intent(ui, typeof(HistoryActivity));
                intent.PutExtra(nameof(RunLines.Pair), pair.Definition.Id).PutExtra(nameof(RunLines.Log), run.Log)
                    .PutExtra(nameof(ui.Title), pair.Definition.Name + ui.GetString(Resource.String.activity_suffix));
                ui.StartActivity(intent);
            });
        }
    }

    internal async Task ShowLines(RunLines request)
    {
        var activity = ui.Page;
        var lines = ScreenHost.Value<LinePage>(await ui.Host.Call("run.lines", request));
        if (ui.Page != activity) return;
        foreach (var line in lines.Items) ui.Label(string.Format(ui.GetString(Resource.String.run_line), line.At.ToLocalTime(), line.Event.What, line.Event.Path, line.Event.Detail, line.Event.Outcome));
        if (lines.Next is {} next) {
            global::Android.Widget.Button more = null;
            more = ui.Button(ui.GetString(Resource.String.more), () => { activity.RemoveView(more); ui.Run(() => ShowLines(request with { After = next, End = lines.End ?? request.End })); });
        }
    }
}
