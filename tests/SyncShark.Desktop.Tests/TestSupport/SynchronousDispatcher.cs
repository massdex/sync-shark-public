using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>Runs host signals inline so a test needs no dispatcher loop.</summary>
public sealed class SynchronousDispatcher : IUiDispatcher
{
    /// <inheritdoc />
    public void Invoke(Action action)
    {
        action();
    }
}
