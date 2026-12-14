using Android.App;
using Android.Content;

namespace SyncShark.Android.Tests;

/// <summary>Holds the tree request open while Android recreates the editor underneath.</summary>
[Activity(Exported = false, Theme = "@android:style/Theme.Translucent.NoTitleBar")]
public sealed class SystemPickerStandIn : Activity
{
    // Redirect only the picker destination; Android owns the request code, caller token and result delivery.
    internal sealed class Redirect : Instrumentation.ActivityMonitor
    {
        public override Instrumentation.ActivityResult? OnStartActivity(Intent? intent)
        {
            if (intent?.Action == Intent.ActionOpenDocumentTree)
                intent.SetClass(Application.Context,Java.Lang.Class.FromType(typeof(SystemPickerStandIn)));
            return null;
        }
    }
}
