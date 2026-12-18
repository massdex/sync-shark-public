using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using K = SyncShark.Core.Contracts.PairActivityKind;

namespace SyncShark.Host.Presentation;

public sealed partial class ActivityReader
{
    /// <summary>Read only live membership; sample byte counters after filtering and slicing.</summary>
    public static ApiResult ReadProgress(ActivityRequest request,IEnumerable<(PairDef Pair,string Log,PairActivitySlot.WorkingFile[] Files)> members,int capacity,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if (request.Action != ActivityRead.Progress || request.Query is not {} q || !ValidQuery(request) || request.Pair == string.Empty ||
            request.DetailLog != null || request.Positions != null || request.Anchor != null || request.Prefix != null || request.Growth != null || request.PreviousDay != null ||
            request.Before <= 0 || request.Take is not int take || take <= 0 || take > capacity || request.First is not int first || first < 0 ||
            request.Count is not int count || count < 0 || count > take-first) return new(ApiResult.Faults.Invalid);
        var matches = new List<(HistoryRow Row,PairActivitySlot.WorkingFile File)>();
        if (Eligible(q)) foreach (var (pair,log,files) in members) {
            if (!Selected(request,pair)) continue;
            foreach (var file in files) {
                ct.ThrowIfCancellationRequested();
                if (file.Ordinal >= request.Before) continue;
                var line = new RunLine(file.Ordinal,pair.Id,log,null,new(RunEventKind.Effect,file.Operation.ToString(),file.Path,file.Previous,LogLine.InProgressOutcome));
                if (Filter(q,line,null,pair.Name,DeviceWords.Device,DeviceWords.Bin) is {} row) matches.Add((row,file));
            }
        }
        matches.Sort((x,y) => y.File.Ordinal.CompareTo(x.File.Ordinal));
        var page = new ActivityPage([],request,false);
        var result = ApiResult.Success with { Value = page };
        long bytes = ApiWire.Frame(PipeFrame.Result,result).Length - sizeof(byte);
        var rows = new List<HistoryRow>();
        foreach (var (row,file) in matches.Take(take)) {
            var item = rows.Count >= first && rows.Count < first+count && file.Total > 0
                ? row with { Line = row.Line with { BytesDone = file.Done, Event = row.Line.Event with { Size = file.Total } } } : row;
            bytes += JsonSerializer.SerializeToUtf8Bytes(item,ApiWire.Json).Length + (rows.Count == 0 ? 0 : 1);
            if (bytes > PipeFrame.MaximumPayload) break;
            rows.Add(item);
        }
        if (rows.Count == 0 && (matches.Count != 0 || bytes > PipeFrame.MaximumPayload)) return new(ApiResult.Faults.Unrepresentable);
        return result with { Value = page with { Rows = [..rows], OlderAvailable = rows.Count < matches.Count } };
    }

    internal static bool Selected(ActivityRequest request,PairDef pair) => (request.Pair==null || request.Pair==pair.Id) &&
        (string.IsNullOrEmpty(request.Account) || request.Account==pair.ConnectionId);

    /// <summary>Whether the selection can include current work.</summary>
    public static bool Eligible(ActivityQuery q) => q.Span == null && q.Show != ActivityFilter.Runs && q.Since <= DateTime.Now && q.Until > DateTime.Now;
    /// <summary>Whether a running member can be executing or reporting file work.</summary>
    public static bool Executing(PairInfo pair) => pair.Running && pair.CurrentLog != null && pair.Activity?.Kind is
        K.Apply or K.Upload or K.Download or K.FinishUpload or K.Move or K.Delete or K.FreeSpace or K.PlaceOnline or K.Record or K.WaitForDropbox;

    /// <summary>Only accept a sample from the selected running logs.</summary>
    public static async Task<ActivityPage?> Sample(ActivityRequest request,Func<Task<ApiResult>> read,Func<IEnumerable<PairInfo>> current,CancellationToken ct) {
        try {
            var reply=await read();
            ct.ThrowIfCancellationRequested();
            if (!reply.IsOk() || ApiExchange.Optional<ActivityPage>(reply) is not {} page || page.Next.Action!=ActivityRead.Progress ||
                page.Next.Before!=request.Before || !SameSelection(page.Next,request) || page.Rows.Length>request.Take) return null;
            var logs=current().Select(p=>(p.Definition.Id,p.CurrentLog)).ToHashSet();
            return page.Rows.All(r=>r.Line.IsWorking && logs.Contains((r.Line.Pair!,r.Line.Log))) ? page : null;
        } catch(Exception e) when(e is IOException or InvalidDataException or TimeoutException or JsonException or System.ComponentModel.WarningException or InvalidOperationException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>One cancellable sampling lifetime per visible selection; no queued ticks or status publications.</summary>
    public static void FollowProgress(ref CancellationTokenSource? source,bool active,CancellationToken token,Func<CancellationToken,Task> sample) {
        if (!active || source?.IsCancellationRequested == true) { source?.Cancel(); source?.Dispose(); source=null; }
        if (!active || source != null) return;
        source=CancellationTokenSource.CreateLinkedTokenSource(token);
        _=Read(source.Token);
        async Task Read(CancellationToken ct) {
            try {
                while (!ct.IsCancellationRequested) {
                    await sample(ct);
                    await Task.Delay(TimeSpan.FromSeconds(1),ct); // Visible progress cadence, not a transfer timeout.
                }
            } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }

    /// <summary>Use one exclusive ordinal boundary, leaving all physical bookmarks alone.</summary>
    public static ActivityRequest? ProgressRequest(ActivityRequest selection,int take,int first,int count,ActivityPage? current=null,
        List<long>? above=null,int move=0,int recorded=0) {
        if (!Eligible(selection.Query) || take <= 0) return null;
        long? before=above is { Count: > 0 } ? above[^1] : null;
        if (move > 0) {
            if (current == null || current.Rows.Length == 0) return null;
            int drop=Math.Min(move,current.Rows.Length - (!current.OlderAvailable && recorded==0 ? 1 : 0));
            if (drop == 0) return null;
            before=current.Rows[drop-1].Line.Sequence;
        } else if (move < 0) {
            if (above == null || above.Count == 0) return null;
            before=above.Count+move > 0 ? above[above.Count+move-1] : null;
        }
        first=Math.Clamp(first,0,take);
        return new(ActivityRead.Progress,selection.Query,selection.Account,selection.Pair,Before:before,Take:take,First:first,Count:Math.Clamp(count,0,take-first));
    }

    /// <summary>Commit only an accepted scroll, then fill remaining places from the recorded window.</summary>
    public static T[] AcceptProgress<T>(ActivityPage? sample,IEnumerable<T> recorded,int take,Func<HistoryRow,T> create,
        List<long>? above=null,ActivityPage? prior=null) {
        if (above != null && sample != null && sample.Next.Before != (above.Count==0 ? null : (long?)above[^1])) {
            if (sample.Next.Before is not {} boundary) above.Clear();
            else if (above.Count!=0 && boundary > above[^1]) {
                while (above.Count!=0 && above[^1]!=boundary) above.RemoveAt(above.Count-1);
            } else foreach(var row in prior!.Rows) { above.Add(row.Line.Sequence); if(row.Line.Sequence==boundary) break; }
        }
        var working=(sample?.Rows ?? []).Select(create);
        return (sample?.OlderAvailable == true ? working : working.Concat(recorded)).Take(take).ToArray();
    }

    /// <summary>Compare query contents without physical cursors or collection identity.</summary>
    public static bool SameSelection(ActivityRequest? a,ActivityRequest b) => a != null && a.Account==b.Account && a.Pair==b.Pair && a.DetailLog==b.DetailLog &&
        a.Query.Operations.SetEquals(b.Query.Operations) && a.Query.Types.SetEquals(b.Query.Types) &&
        (a.Query with { Operations=b.Query.Operations, Types=b.Query.Types })==b.Query;
}
