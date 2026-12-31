using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>Reads one Activity window over the selected pairs, from the index where it has one.</summary>
internal sealed class ActivityReads(Host host)
{
    internal async Task<ApiResult> Read(ActivityRequest request, Func<object?,Task> progress, CancellationToken ct) {
        if(request.Action==ActivityRead.Progress) return Presentation.ActivityLiveRows.ReadProgress(request,
            host.WorkingFiles(request),host.Settings.StoragePageSize,DeviceWords.Device,DeviceWords.Bin,ct);
        async Task<List<PairInfo>> Selected() {
            var result = new List<PairInfo>();
            if (host.Store is not {} store) return result;
            void Add(PairDef pair) {
                if (!Presentation.ActivityReader.Selected(request,pair)) return;
                result.Add(new(pair,false,null,null,null,CurrentLog:host.CurrentLog(pair.Id)?.Id));
            }
            if (request.Pair is {} id) {
                if (store.Pairs.Find(id) is {} pair) Add(pair);
            } else await foreach (var pair in store.Pairs.After(string.Empty,ct)) Add(pair);
            return result;
        }
        var pairs = await Selected();
        var index=request.Query is {Span:null,SpanEnd:null} && request.DetailLog==null ? host.Index : null;
        var names=pairs.ToDictionary(p=>p.Definition.Id,p=>p.Definition.Name);
        var search=Presentation.ActivityReader.Matches(request.Query?.Search ?? string.Empty,DeviceWords.Device,DeviceWords.Bin,out var field,out var label);
        var window=index==null ? null : new ActivityBlockWindow(host.Settings);
        Task<ApiResult> Slice(RunLines input,CancellationToken token,Func<DateTime,Task>? previous) => index==null
            ? host.RunReader.Lines(input,token,previous)
            : host.RunReader.Read(input,token,previous,index,request,names[input.Pair],field,label,window);
        var result = await Presentation.ActivityReader.ReadPage(request,pairs,host.RunReader.Runs,Slice,
            host.Settings.StoragePageSize,DeviceWords.Device,DeviceWords.Bin,progress,ct,search);
        var current = await Selected();
        if (!pairs.Select(p => p.Definition.Id).SequenceEqual(current.Select(p => p.Definition.Id))) return new(ApiResult.Stale);
        if (result.Value is ActivityPage page && !pairs.Select(p => p.Definition.Name).SequenceEqual(current.Select(p => p.Definition.Name))) {
            names = current.ToDictionary(p => p.Definition.Id,p => p.Definition.Name);
            var rows = page.Rows.Select(row => row with { PairName = names[row.Line.Pair!] }).ToArray();
            result = result with { Value = page with { Rows = rows } };
        }
        return result;
    }
}
