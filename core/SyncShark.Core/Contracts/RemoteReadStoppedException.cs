namespace SyncShark.Core.Contracts;

/// <summary>A remote observation cannot resume until the user restores the account or root.</summary>
public class RemoteReadStoppedException(TextKey cause, string message) : Exception(message)
{
    public TextKey Cause { get; } = cause;
}
