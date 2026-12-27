using System.Runtime.CompilerServices;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>Reads the saved pairs with their live state, notice count and Repair history.</summary>
internal sealed class PairReads(Host host)
{
    internal async Task<PairInfo> Info(PairDef pair,bool definitionOnly,CancellationToken ct) =>
        await TryInfo(pair,definitionOnly,ct) ?? throw new KeyNotFoundException(Text.Get(TextKey.PairUnknown,(TextArg.Pair,pair.Id)));
    private async Task<PairInfo?> TryInfo(PairDef pair,bool definitionOnly,CancellationToken ct) {
        var (status,log,activity)=host.LivePair(pair.Id);
        var phase=status?.Phase.ToString() ?? (pair.Rules.Paused && host.resumes.DiskFull(pair.Id) ? nameof(PairPhase.DiskFull) : null);
        var attached=status?.ObservationAttached ?? false;
        var canCancel = status?.CanCancelRepair == true;
        if (definitionOnly) return Fit(new(pair,status != null,phase,null,null,CurrentLog:log?.Id,Activity:activity,HoldReason:host.HoldReason,ObservationAttached:attached,CanCancelRepair:canCancel));
        // The store groups item and derived notices; a pair-level error has no item key.
        if (await host.Store!.Notices.NoticeCountsAsync(pair.Id,false,ct) is not {} counts) return null;
        var notices = counts.Values.Sum() + (pair.LastError == null ? 0 : 1);
        var history = await host.RunReader.History(pair.Id,ct);
        return Fit(new(pair,status != null,phase,notices,history.Success,log?.Snapshot.Full,history.Latest,history.Complete,
            pair.LastError is {} error ? Render.Reason(pair,error) : null,log?.Id,activity,host.HoldReason,attached,canCancel));
    }
    private static PairInfo Fit(PairInfo row) {
        if(row.Activity is not {} a) return row;
        static bool Fits(PairInfo value) => ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Ok,new Page<PairInfo>([value],value.Definition.Id))).Length-sizeof(byte)<=PipeFrame.MaximumPayload;
        if(Fits(row)) return row;
        row=row with { Activity=a with {ReadPath=null,WritePath=null,RepairFolder=null,WaitReason=null} };
        return Fits(row)?row:row with {Activity=null};
    }
    internal async IAsyncEnumerable<(string,PairInfo)> Pairs(PageFrom input,[EnumeratorCancellation] CancellationToken ct) {
        if (host.Store is not {} store) yield break;
        await foreach (var pair in store.Pairs.After(input.After ?? "",ct))
            if (await TryInfo(pair,input.DefinitionOnly,ct) is {} row) yield return (pair.Id,row);
    }
}
