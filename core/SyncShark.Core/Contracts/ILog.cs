namespace SyncShark.Core.Contracts;

/// <summary>Receives engine log lines.</summary>
public interface ILog
{
    /// <summary>Writes one line of log text.</summary>
    void Line(string text);
}
