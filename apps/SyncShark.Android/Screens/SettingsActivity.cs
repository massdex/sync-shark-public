using Android.App;

namespace SyncShark.Android.Screens;

/// <summary>Shows device and account settings, refreshing when sign-in returns.</summary>
[Activity]
public sealed class SettingsActivity : ScreenActivity
{
    private Settings settings;
    protected override void OnResume()
    {
        base.OnResume();
        (settings ??= new Settings(this)).Show();
    }
}
