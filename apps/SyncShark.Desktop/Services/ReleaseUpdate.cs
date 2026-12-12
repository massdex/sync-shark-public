namespace Massdex.SyncShark.Desktop.Services;

internal sealed record ReleaseUpdate(Version Version, string Notes, string Setup, long Bytes, long SumsBytes);
