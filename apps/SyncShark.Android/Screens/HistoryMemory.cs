using System.Collections.Generic;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

/// <summary>Only physical bookmarks survive configuration changes, never the screen or its rows.</summary>
internal sealed class HistoryMemory : AndroidX.Lifecycle.ViewModel
{
    internal (ActivityRequest Request, ActivityRequest Retry, int First, int Top, List<HistoryKey> Above) Reading, ParentReading;
}
