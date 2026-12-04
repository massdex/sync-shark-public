using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>The fake host's mutable data and settings, shared by its job-sized services.</summary>
internal sealed class FakeHostState
{
    internal object Gate { get; } = new();

    internal List<FakePairState> Pairs { get; } = [];

    internal Dictionary<string, FakeRunState> Runs { get; } = new(StringComparer.Ordinal);

    internal HostReachability Reachability { get; set; } = HostReachability.Ok;

    internal bool GlobalPaused { get; set; }

    internal HostCompatibility Compatibility { get; set; } = HostCompatibility.Compatible;

    internal string? CompatibilityMessage { get; set; }

    internal string? StartupNotice { get; set; }

    internal bool StartupRefused { get; set; }

    internal HostStartResult? ScriptedStart { get; set; }

    internal bool SimulateLive { get; set; }

    internal void LoadSample(FakeHostSample sample)
    {
        Pairs.AddRange(sample.Pairs);
        foreach (var run in sample.Runs.Values)
        {
            Runs[run.RunId] = run;
        }

    }

    internal FakePairState? FindPair(string pairId)
    {
        return Pairs.Find(pair => string.Equals(pair.PairId, pairId, StringComparison.Ordinal));
    }

    internal bool TryGetUnavailable(out ChangeOutcome outcome, out string? text)
    {
        text = null;
        switch (Reachability)
        {
            case HostReachability.NotRunning:
                outcome = ChangeOutcome.HostNotRunning;
                return true;
            case HostReachability.NoAnswer:
                outcome = ChangeOutcome.LostReply;
                return true;
            case HostReachability.NotTrusted:
                outcome = ChangeOutcome.HostNotTrusted;
                return true;
            case HostReachability.VersionMismatch:
                outcome = ChangeOutcome.Refused;
                text = CompatibilityMessage ?? FakeHostText.HostCannotServe;
                return true;
            default:
                outcome = ChangeOutcome.Done;
                return false;
        }
    }
}
