using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.ViewModels;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>Shared neutral sample identities and reads for the tests.</summary>
public static class TestHost
{
    /// <summary>The sample pair with stored and automatic exclusions.</summary>
    public const string DesignPairId = "pair-design";

    /// <summary>The sample pair nested inside the first.</summary>
    public const string ArchivePairId = "pair-archive";

    /// <summary>The sample pair with open notices, a failed run and an unavailable run.</summary>
    public const string TeamPairId = "pair-team";

    /// <summary>The sample pair that is off.</summary>
    public const string PhotosPairId = "pair-photos";

    /// <summary>The sample work account id.</summary>
    public const string WorkAccountId = "acct-work";

    /// <summary>Creates the deterministic fake host (no live simulation).</summary>
    public static FakeHostClient CreateHost(FakeHostScenario scenario = FakeHostScenario.Default)
    {
        return new FakeHostClient(scenario);
    }

    /// <summary>The effective usability of one status read.</summary>
    public static bool Usable(HostStatusResult status)
    {
        return HostConnectionStateMapper.IsUsable(HostConnectionStateMapper.Map(status));
    }

    internal static async Task<RunSummary> DesignAutoSyncSummaryAsync(IHostClient host) =>
        (await host.GetRecentRunsAsync(DesignPairId, CancellationToken.None)).Runs.Single(run => run.RunId == "run-design-autosync");

    /// <summary>Reads the status once.</summary>
    public static async Task<HostStatusResult> ReadStatusAsync(IHostClient host)
    {
        return await host.GetStatusAsync(CancellationToken.None);
    }

    /// <summary>Finds one pair in a status read.</summary>
    public static PairStatus Pair(HostStatusResult status, string pairId)
    {
        return status.Pairs.Single(pair => pair.PairId == pairId);
    }
}
