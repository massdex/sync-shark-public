namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>The fake host's visible wording, loaded from the owned fake-strings data file.</summary>
internal static class FakeHostText
{
    internal static string CompatibilityMismatch => FakeStrings.Get(nameof(CompatibilityMismatch));
    internal static string StartupRefused => FakeStrings.Get(nameof(StartupRefused));
    internal static string HostDidNotAnswer => FakeStrings.Get(nameof(HostDidNotAnswer));
    internal static string NotTrusted => FakeStrings.Get(nameof(NotTrusted));
    internal static string HostCannotServe => FakeStrings.Get(nameof(HostCannotServe));
    internal static string AccountNotConnected => FakeStrings.Get(nameof(AccountNotConnected));
    internal static string AccountLocked => FakeStrings.Get(nameof(AccountLocked));
    internal static string PairMissing => FakeStrings.Get(nameof(PairMissing));
    internal static string RepairBlocked => FakeStrings.Get(nameof(RepairBlocked));

    internal static string NoRun(string runId)
    {
        return string.Format(FakeStrings.Get("NoRun"), runId);
    }
}
