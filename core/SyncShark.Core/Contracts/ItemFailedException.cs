namespace SyncShark.Core.Contracts;

/// <summary>One item or file action failed for a reason the user can act on; the message names the supplied path and the cause.</summary>
public sealed class ItemFailedException(string path, TextKey cause, Exception? inner, string? refusedHash = null) : Exception(Text.Get(cause, (TextArg.Path, path), (TextArg.Message, inner?.Message ?? "")), inner)
{
    /// <summary>The hash of the file version the recycle bin refused, when the cause names one.</summary>
    public string? RefusedHash { get; } = refusedHash;
    /// <summary>The path the thrower supplied for the failed item: pair-relative, a pair root or a full path, depending on the caller.</summary>
    public string Path { get; } = path;
    /// <summary>The text key that explains the failure to the user.</summary>
    public TextKey Cause { get; } = cause;
}
