namespace SyncShark.Core.Contracts;

/// <summary>Signals that the observed item no longer matches the facts an operation relied on.</summary>
public class ChangedUnderneathException(string path, Exception? inner = null) : Exception(Text.Get(TextKey.FailChanged, (TextArg.Path, path)), inner) {
    /// <summary>The path whose observed facts changed.</summary>
    public string Path { get; } = path;
}
