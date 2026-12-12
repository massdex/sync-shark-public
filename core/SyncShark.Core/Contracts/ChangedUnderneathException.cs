namespace SyncShark.Core.Contracts;

public class ChangedUnderneathException(string path, Exception? inner = null) : Exception(Text.Get(TextKey.FailChanged, (TextArg.Path, path)), inner) { public string Path { get; } = path; }
