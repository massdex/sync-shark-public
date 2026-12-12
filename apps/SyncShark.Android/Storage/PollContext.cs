#nullable enable
using System.Threading;
using Handler = Android.OS.Handler;

namespace SyncShark.Android.Storage;

// Only this pump posts here; awaiting the writer and recorder leaves at most one continuation.
internal sealed class PollContext(Handler handler) : SynchronizationContext
{
    public override void Post(SendOrPostCallback callback, object? state) => handler.Post(() => callback(state));
}
