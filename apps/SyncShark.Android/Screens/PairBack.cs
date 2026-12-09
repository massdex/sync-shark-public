using System;
using Android.Window;

namespace SyncShark.Android.Screens;

/// <summary>Routes a platform Back gesture to the current editor.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("android33.0")]
internal sealed class PairBack(Action leave) : Java.Lang.Object, IOnBackInvokedCallback
{
    public void OnBackInvoked() => leave();
}
