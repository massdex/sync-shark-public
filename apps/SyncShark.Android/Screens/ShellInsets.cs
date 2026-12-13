using Android.Views;

namespace SyncShark.Android.Screens;

/// <summary>The sole owner of safe space around the shell, including the keyboard.</summary>
internal sealed class ShellInsets : Java.Lang.Object, View.IOnApplyWindowInsetsListener
{
    public WindowInsets OnApplyWindowInsets(View view, WindowInsets insets)
    {
        var safe = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout() | WindowInsets.Type.Ime());
        view.SetPadding(safe.Left, safe.Top, safe.Right, safe.Bottom);
        return WindowInsets.Consumed;
    }
}
