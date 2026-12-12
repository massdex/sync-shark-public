using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>The fake host's mutable data and settings, shared by its job-sized services.</summary>
internal sealed class FakeHostState
{
    internal object Gate { get; } = new();

    /// <summary>The configured pairs in the shape the host serves them; commands change them and run reads check them.</summary>
    internal Dictionary<string, PairInfo> Pairs { get; } = new(StringComparer.Ordinal);

    internal Dictionary<string, FakeRunState> Runs { get; } = new(StringComparer.Ordinal);

    internal HostReachability Reachability { get; set; } = HostReachability.Ok;


    internal HostCompatibility Compatibility { get; set; } = HostCompatibility.Compatible;

    internal string? CompatibilityMessage { get; set; }

    internal string? StartupNotice { get; set; }

    internal bool StartupRefused { get; set; }

    internal HostStartResult? ScriptedStart { get; set; }

    internal bool SimulateLive { get; set; }

    /// <summary>
    /// The reply every fixture read and command gets while the simulated host is not serving, as the live adapter's
    /// connection reports it; null when it serves.
    /// </summary>
    internal ApiResult? Unreachable() => Reachability switch
    {
        HostReachability.Ok => null,
        HostReachability.NotRunning => new(ApiResult.NotRunning),
        HostReachability.NotTrusted => new(ApiResult.NotTrusted),
        HostReachability.VersionMismatch => new(ApiResult.Unsupported, Reason: CompatibilityMessage),
        _ => new(ApiResult.Unavailable, Reason: FakeHostText.HostDidNotAnswer),
    };

    /// <summary>
    /// The reply every fixture command, stream and history read gets when the host cannot serve it: the connection first, then a
    /// startup refusal, as the live host answers each call except its status read; null when it serves.
    /// </summary>
    internal ApiResult? NotServing() => Unreachable() ?? (StartupRefused ? new(ApiResult.NotReady, Reason: StartupNotice) : null);
}
