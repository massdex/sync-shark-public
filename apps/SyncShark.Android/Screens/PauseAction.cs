namespace SyncShark.Android.Screens;

/// <summary>Chooses the one Pause/Resume icon and label for a pair's paused state.</summary>
internal static class PauseAction
{
    internal static (int Label,int Icon) For(bool paused) =>
        paused?(Resource.String.resume,Resource.Drawable.ic_resume):(Resource.String.home_pause,Resource.Drawable.ic_pause);
}
