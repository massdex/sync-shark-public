using Android.App;

namespace SyncShark.Android.Screens;

/// <summary>Shows device and account settings, refreshing when sign-in returns.</summary>
[Activity(Exported = false, Theme = "@style/ShellTheme", Label = "@string/settings")]
public sealed class SettingsActivity : ScreenActivity
{
    protected override void OnResume()
    {
        base.OnResume();
        new Settings(this).Show();
    }
}
