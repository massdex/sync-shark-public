namespace SyncShark.Core.LocalFeed;

public static class LocalErrors
{
    internal const int ErrorAlreadyExists = 183;
    internal static bool Missing(int hr) => throw new NotImplementedException();
    internal static bool FileIdInfoUnsupported(int code) => throw new NotImplementedException();
    public static bool IsFileFailure(Exception error) => throw new NotImplementedException();
    public static TextKey Cause(Exception error, TextKey fallback) => throw new NotImplementedException();
    public static T Trace<T>(T error, string operation, int? code = null) where T : Exception => throw new NotImplementedException();
}
public class ChangedUnderneathException(string path, Exception? inner = null) : Exception(Text.Get(TextKey.FailChanged, (TextArg.Path, path)), inner) { public string Path { get; } = path; }
public sealed class ItemFailedException(string path, TextKey cause, Exception? inner) : Exception(Text.Get(cause, (TextArg.Path, path), (TextArg.Message, inner?.Message ?? "")), inner) { public string Path { get; } = path; public TextKey Cause { get; } = cause; }
