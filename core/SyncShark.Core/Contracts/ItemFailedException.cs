namespace SyncShark.Core.Contracts;

/// <summary>One item failed for a reason the user can act on; the item stays unsynced and is retried.</summary>
public sealed class ItemFailedException(string path, TextKey cause, Exception? inner, string? refusedHash = null) : Exception(Text.Get(cause, (TextArg.Path, path), (TextArg.Message, inner?.Message ?? "")), inner)
{
    /// <summary>The hash of the file version the recycle bin refused, when the cause names one.</summary>
    public string? RefusedHash { get; } = refusedHash;
    /// <summary>The pair-relative path of the item that failed.</summary>
    public string Path { get; } = path;
    /// <summary>The text key that explains the failure to the user.</summary>
    public TextKey Cause { get; } = cause;
}
