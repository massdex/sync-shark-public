using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>Shared neutral sample identities and reads for the tests.</summary>
public static class TestHost
{
    internal static PairInfo Pair(string id,string name,string local,string remote,string account) => new(new(id,name,local,remote,"dropbox",account,new([],[],FirstSyncs:[new("",default,global::SyncShark.Core.Contracts.OneSidePolicy.RespectDeletes)]),null,null),true,null,0,null,ObservationAttached:true);
    /// <summary>The default page length, which a page made without settings uses.</summary>
    internal static int PageSize { get; } = global::SyncShark.Core.Contracts.SettingsParser.Load().StoragePageSize;
    /// <summary>The pair editor on a released host.</summary>
    internal static PairsViewModel Editor(ReleasedCommandHost host, RecordingDialogService dialogs) => new(host, dialogs, new RecordingExternalActions(), new ConnectionsViewModel(host, new RecordingExternalActions()));
    internal static (ItemInfo,bool) Notice(string text,string? path,string? version,bool hidden=false) => (new(path,Text:text,Version:version,Actions:hidden?["restore"]:[..new[]{"retry","exclude","ignore"},..path==null?[]:new[]{"mute"},..version==null?[]:new[]{"deleteRefusedVersion"}]),hidden);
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

    internal static async Task<string> DesignAutoSyncLogAsync(IHostClient host) =>
        Assert.IsType<Page<RunInfo>>((await host.ListLogsAsync(new(DesignPairId),CancellationToken.None)).Value).Items.Single(run => run.Log.EndsWith("autosync", StringComparison.Ordinal)).Log;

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
        var items=rows.Select(line=>new LogLineInfo(line.At??DateTimeOffset.UnixEpoch,line.Event)).ToArray();
        return new("ok",new LinePage(items,items.Length,null));
    }
}
