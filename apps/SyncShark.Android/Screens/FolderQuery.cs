using System;
using System.Threading;
using System.Threading.Tasks;

namespace SyncShark.Android.Screens;

/// <summary>Only the current folder query can publish to its view.</summary>
internal sealed class FolderQuery(ScreenActivity ui)
{
    private CancellationTokenSource? current;
    internal bool Running => current != null;
    internal void Cancel() => current?.Cancel();
    internal void Start(Func<CancellationToken,Task> read)
    {
        Cancel();
        var request = current = CancellationTokenSource.CreateLinkedTokenSource(ui.Token);
        ui.Run(async () => {
            try { await read(request.Token); }
            finally { if (current == request) current = null; request.Dispose(); }
        },request.Token);
    }
}
