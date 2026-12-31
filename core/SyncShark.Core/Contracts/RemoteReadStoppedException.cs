namespace SyncShark.Core.Contracts;

/// <summary>A remote observation cannot resume until the user restores the account or root.</summary>
public class RemoteReadStoppedException(TextKey cause, string message) : Exception(message)
{
    /// <summary>The text key that tells the user what to restore.</summary>
    public TextKey Cause { get; } = cause;
    /// <summary>Whether no item can be asked about any more, because the account moved to another space or its sign-in was lost: it is the pair's failure and never one item's.</summary>
    public static bool StopsPair(Exception e) =>
        e is RemoteReadStoppedException { Cause: TextKey.AccountMoved or TextKey.GoogleReconnect or TextKey.GoogleConnectAgain };
}
