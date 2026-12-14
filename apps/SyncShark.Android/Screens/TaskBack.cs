using System;
using AndroidX.Activity;

namespace SyncShark.Android.Screens;

/// <summary>Consumes Back only while an in-app destination has a return action.</summary>
internal sealed class TaskBack(Action leave) : OnBackPressedCallback(false)
{
    public override void HandleOnBackPressed() => leave();
}
