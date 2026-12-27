namespace SyncShark.Core.Contracts;

/// <summary>Receives engine log lines.</summary>
public interface ILog
{
    /// <summary>Writes one line of log text.</summary>
    void Line(string text);
    /// <summary>The last append error, cleared by a successful write.</summary>
    Exception? LastFailure => null;
}
