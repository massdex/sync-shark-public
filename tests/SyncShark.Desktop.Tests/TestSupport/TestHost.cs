using Massdex.SyncShark.Desktop.ViewModels.Runs;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.ViewModels;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>Shared neutral sample identities and reads for the tests.</summary>
public static class TestHost
{
    internal static PairInfo Pair(string id,string name,string local,string remote,string account) => new(new(id,name,true,local,remote,"dropbox",account,new([],[]),default,false,null,null),true,null,0,null);
    internal static (ItemInfo,bool) Notice(string text,string? path,string? version,bool hidden=false) => (new(path,Text:text,Version:version,Actions:hidden?["restore"]:version==null?["retry","ignore"]:["retry","ignore","deleteRefusedVersion"]),hidden);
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
    public static bool Usable(StatusRead status)
    {
        return HostConnectionStateMapper.IsUsable(HostConnectionStateMapper.Map(status));
    }

    internal static async Task<RunRowViewModel> DesignAutoSyncSummaryAsync(IHostClient host) =>
        RunRowViewModel.Recent(Assert.IsType<Page<RunInfo>>((await host.GetRecentRunsAsync(DesignPairId,CancellationToken.None)).Value).Items,null).Single();

    /// <summary>Reads the status once.</summary>
    public static async Task<StatusRead> ReadStatusAsync(IHostClient host)
    {
        return await host.GetStatusAsync(CancellationToken.None);
    }

    /// <summary>Finds one pair in a status read.</summary>
    public static PairInfo Pair(StatusRead status, string pairId)
    {
        return status.Pairs.Single(pair => pair.Definition.Id == pairId);
    }
    internal static ApiResult Lines(IEnumerable<RunLine> rows) {
        var items=rows.Select(line=>new LogLineInfo(DateTimeOffset.UnixEpoch,new(line.IsPerFile?global::SyncShark.Cli.Shared.RunEventKind.Effect:global::SyncShark.Cli.Shared.RunEventKind.Stage,line.Text,"","",""))).ToArray();
        return new("ok",new LinePage(items,items.Length,null));
    }
}
