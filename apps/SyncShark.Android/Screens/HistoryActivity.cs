using Android.App;
using Android.OS;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

/// <summary>Opens the activity list or a run detail on the native back stack.</summary>
[Activity(Exported = false, Theme = "@style/ShellTheme", Label = "@string/activity")]
public sealed class HistoryActivity : ScreenActivity
{
    protected override void OnCreate(Bundle state)
    {
        base.OnCreate(state);
        var screen = new ActivityScreen(this);
        if (Intent.GetStringExtra(nameof(RunLines.Log)) is not {} log) { Run(screen.Show); return; }
        StartPage(Intent.GetStringExtra(nameof(Title)));
        Run(() => screen.ShowLines(new RunLines(Intent.GetStringExtra(nameof(RunLines.Pair)), log, ShowFiles: true)));
    }
}
