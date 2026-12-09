namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>The fake host's visible wording, loaded from the owned fake-strings data file.</summary>
internal static class FakeHostText
{
    internal static string CompatibilityMismatch => FakeStrings.Get(nameof(CompatibilityMismatch));
    internal static string StartupRefused => FakeStrings.Get(nameof(StartupRefused));
    internal static string HostDidNotAnswer => FakeStrings.Get(nameof(HostDidNotAnswer));
    internal static string NotTrusted => FakeStrings.Get(nameof(NotTrusted));
    internal static string HostCannotServe => FakeStrings.Get(nameof(HostCannotServe));
    internal static string RefusedChange => FakeStrings.Get(nameof(RefusedChange));
    internal static string PairNameMissing => FakeStrings.Get(nameof(PairNameMissing));
    internal static string LocalFolderUnavailable => FakeStrings.Get(nameof(LocalFolderUnavailable));
    internal static string DropboxPathSlash => FakeStrings.Get(nameof(DropboxPathSlash));
    internal static string AccountNotConnected => FakeStrings.Get(nameof(AccountNotConnected));
    internal static string AccountLocked => FakeStrings.Get(nameof(AccountLocked));
    internal static string PairMissing => FakeStrings.Get(nameof(PairMissing));
    internal static string PathOutsidePair => FakeStrings.Get(nameof(PathOutsidePair));
    internal static string InvalidIgnoreRule => FakeStrings.Get(nameof(InvalidIgnoreRule));
    internal static string RepairBlocked => FakeStrings.Get(nameof(RepairBlocked));
    internal static string RepairStarted => FakeStrings.Get(nameof(RepairStarted));
    internal static string ScanningPc => FakeStrings.Get(nameof(ScanningPc));
    internal static string RepairCompleted => FakeStrings.Get(nameof(RepairCompleted));
    internal static string AutoSyncStarted => FakeStrings.Get(nameof(AutoSyncStarted));
    internal static string Comparing128 => FakeStrings.Get(nameof(Comparing128));
    internal static string Compared64 => FakeStrings.Get(nameof(Compared64));
    internal static string UploadedAutoSyncNote => FakeStrings.Get(nameof(UploadedAutoSyncNote));
    internal static string AutoSyncFinished => FakeStrings.Get(nameof(AutoSyncFinished));

    internal static string NoRun(string runId)
    {
        return string.Format(FakeStrings.Get("NoRun"), runId);
    }
}
