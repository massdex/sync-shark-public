namespace SyncShark.Core.LocalFeed;

public sealed class ItemFailedException(string path, TextKey cause, Exception? inner) : Exception(Text.Get(cause, (TextArg.Path, path), (TextArg.Message, inner?.Message ?? "")), inner) { public string Path { get; } = path; public TextKey Cause { get; } = cause; }
