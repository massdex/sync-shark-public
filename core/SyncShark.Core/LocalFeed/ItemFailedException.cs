namespace SyncShark.Core.LocalFeed;

public sealed class ItemFailedException(string path, TextKey cause, Exception? inner, string? refusedHash = null) : Exception(Text.Get(cause, (TextArg.Path, path), (TextArg.Message, inner?.Message ?? "")), inner) { public string? RefusedHash { get; } = refusedHash; public string Path { get; } = path; public TextKey Cause { get; } = cause; }
