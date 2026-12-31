using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using static SyncShark.Host.Presentation.ActivityReader;

namespace SyncShark.Host.Presentation;

/// <summary>Reads the live rows of Activity from executing pairs in start order.</summary>
public static class ActivityLiveRows
{
    /// <summary>Seek in start order without opening any historical source.</summary>
    public static ApiResult ReadProgress(ActivityRequest q,IEnumerable<(PairDef Pair,string Log,PairActivitySlot.WorkingFile[] Files)> live,
        int capacity,string device,string bin,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if(q.Action!=ActivityRead.Progress || q.Query==null || !Current(q.Query) || q.Account!=null && string.IsNullOrWhiteSpace(q.Account) || q.Pair!=null && string.IsNullOrWhiteSpace(q.Pair) || q.Before<=0 ||
            q.Take is not >0 || q.Take>capacity || q.First is not >=0 || q.Count is not >=0 || q.Count>q.Take-q.First ||
            q.Move==0 || q.Move>q.Take || q.Move< -q.Take || q.Move!=null && q.Before==null || !ActivityAdmission.ValidQuery(q) || !Fit(q)) return new(ApiResult.Faults.Invalid);
        var search=Matches(q.Query.Search,device,bin);
        var matches=(from source in live from file in source.Files
            let line=RunLine.Working(source.Pair.Id,source.Log,file)
            where Matches(q.Query,line,null,source.Pair.Name,search)
            orderby file.Sequence descending select (file,row:new HistoryRow(line,null,source.Pair.Name))).ToArray();
        int edge=q.Before==null?0:matches.TakeWhile(x=>x.file.Sequence>=q.Before).Count();
        int start=Math.Max(0,edge+Math.Min(0,q.Move??0)), end=start+Math.Min(matches.Length-start,q.Take.Value);
        var next=q with {Move=null,Before=start==0?null:matches[start-1].file.Sequence};
        var rows=new List<HistoryRow>();
        long room=Remaining(ApiResult.Success with {Value=new ActivityPage([],next,false)});
        // On the way back pack the adjacent suffix first, then continue into the old window.
        for(int n=0;n<end-start;n++) {
            ct.ThrowIfCancellationRequested();
            int i=start+n<edge?edge-1-n:start+n;
            var (file,row)=matches[i];
            if(i-start>=q.First && i-start-q.First<q.Count && file.Total!=null) row=row with {Line=row.Line with {BytesDone=file.Done}};
            room-=RowSize(row)+(n==0?0:1);
            if(room<0) {
                if(n==0) return new(ApiResult.Faults.Unrepresentable);
                if(i<edge) {
                    start=i+1;
                    next=next with {Before=matches[i].file.Sequence};
                }
                break;
            }
            rows.Add(row);
        }
        rows.Reverse(0,edge-start);
        var reply=ApiResult.Success with {Value=new ActivityPage([..rows],next,start+rows.Count<matches.Length)};
        return Fit(next) && Remaining(reply)>=0 ? reply : new(ApiResult.Faults.Unrepresentable);
    }
}
