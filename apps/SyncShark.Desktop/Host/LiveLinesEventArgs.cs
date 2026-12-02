using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host;

/// <summary>One run’s newly delivered lines; arrival order is not sequence order.</summary>
public sealed class LiveLinesEventArgs : EventArgs
{
    /// <summary>Creates the event with one run's newly arrived lines.</summary>
    public LiveLinesEventArgs(string runId, IReadOnlyList<RunLine> lines)
    {
        RunId = runId;
        Lines = lines;
    }

    /// <summary>The run these lines belong to.</summary>
    public string RunId { get; }

    /// <summary>The delivered rows with their sequence identities.</summary>
    public IReadOnlyList<RunLine> Lines { get; }
}
