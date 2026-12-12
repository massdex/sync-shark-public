using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host;

/// <summary>One run’s newly delivered lines; arrival order is not sequence order.</summary>
public sealed class LiveLinesEventArgs : EventArgs
{
    /// <summary>Creates the event with one run's newly arrived lines.</summary>
    public LiveLinesEventArgs(string runId, IReadOnlyList<RunLine> lines,string? error=null,bool closed=false,long? position=null)
    {
        RunId = runId;
        Lines = lines;
        Error = error; Closed=closed;Position=position;
    }

    /// <summary>The run these lines belong to.</summary>
    public string RunId { get; }

    /// <summary>The reason the live read stopped, if any.</summary>
    public string? Error { get; }

    public bool Closed {get;}
    public long? Position {get;}

    /// <summary>The delivered rows with their sequence identities.</summary>
    public IReadOnlyList<RunLine> Lines { get; }
}
