namespace SyncShark.Core.Contracts;

/// <summary>A remote observation cannot resume until the user restores the account or root.</summary>
public class RemoteReadStoppedException(TextKey cause, string message) : Exception(message)
{
    /// <summary>The text key that tells the user what to restore.</summary>
    public TextKey Cause { get; } = cause;
}
