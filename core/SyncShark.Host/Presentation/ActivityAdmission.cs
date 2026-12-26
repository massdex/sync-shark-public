using System;
using System.Collections.Generic;
using System.Linq;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>Checks an Activity request before any log is read: its filter, and each bookmark against the bounds the same request gives.</summary>
internal static class ActivityAdmission
{
    /// <summary>Whether the filter, run span and prior day are ones the request's action can use.</summary>
    internal static bool ValidQuery(ActivityRequest request) {
        var query=request.Query;
        if (query.Until <= query.Since || query.Search == null || query.Operations == null || query.Types == null ||
            query.Show is not (ActivityFilter.FileChanges or ActivityFilter.Runs or ActivityFilter.AllActivity) ||
            query.Operations.Any(op => !ActivityMatch.Operations.Any(choice => choice.Key == op)) || query.Types.Any(t => !Enum.IsDefined(t)) ||
            query.Category is < RunHistory.Upload or > RunHistory.Move || (query.Span == null) != (request.DetailLog == null) ||
            query.Span is {} run && (request.Pair == null || string.IsNullOrEmpty(request.DetailLog) || !RunHistory.IsKind(run.Kind) ||
                run.Trigger == null || string.IsNullOrEmpty(run.Outcome) || run.Start == default) ||
            request.PreviousDay is {} day && (day != day.Date || day >= query.Since) ||
            (query.SpanEnd != null && (query.Span == null || query.SpanEnd <= 0))) return false;
        return request.Action!=ActivityRead.Progress || request.Positions==null && request.Anchor==null && request.Prefix==null && request.Growth==null && request.PreviousDay==null;
    }

    /// <summary>Whether every bookmark names a selected pair and lies inside the bounds this same request gives for its log.</summary>
    internal static bool Admits(ActivityRequest request,int capacity,IReadOnlyDictionary<string,string> names,IReadOnlyList<PairInfo> pairs) {
        static bool Markers(Dictionary<string,DateTimeOffset>? ends) => ends == null || ends.All(x => RunHistory.IsKind(x.Key) && x.Value != default);
        if(!ValidQuery(request)) return false;
        if (request.Action == ActivityRead.Open)
            return request.Positions == null && request.Anchor == null && request.Prefix == null && request.Growth == null && request.PreviousDay == null;
        if (request.Positions == null || request.Anchor == null || request.Anchor.Length > capacity || request.Prefix?.Length > capacity ||
            request.Prefix is { Length: 0 } || !Enum.IsDefined(request.Action) ||
            request.Action == ActivityRead.Older && request.Anchor.Length + (request.Prefix?.Length ?? 0) > capacity ||
            request.Action == ActivityRead.Retry && request.Prefix != null ||
            request.Growth != null && (request.Action != ActivityRead.Newer || request.Prefix != null)) return false;
        if (request.DetailLog != null && request.Positions.Length != 1 ||
            request.Action == ActivityRead.Older && !request.Positions.Any(p => p?.Head != null) ||
            request.Action == ActivityRead.Retry && !request.Positions.Any(p => p?.Fault != null)) return false;
        static bool ValidFailure(HistoryPosition pos) => pos.FailedRead is not {} f ? pos.Fault == null :
            !string.IsNullOrEmpty(pos.Fault) && f.Pair == pos.Pair && f.Log == pos.Log && f.After >= 0 && !(f.End < f.After) &&
            (f.Older == null ? f.End != null && f.After <= pos.Forward : f.After == 0 && f.Older.Before is not < 0 && !(f.Older.Before > pos.Forward));
        var bounds = new Dictionary<(string Pair,string Log),(long Lower,long Forward,bool Closed)>();
        foreach (var pos in request.Positions) {
            if (pos == null || string.IsNullOrEmpty(pos.Pair) || string.IsNullOrEmpty(pos.Log) || !names.ContainsKey(pos.Pair) ||
                request.DetailLog != null && request.DetailLog != pos.Log || pos.End < 0 || pos.Forward < 0 || pos.End > pos.Forward ||
                pos.Before < 0 || pos.Before > pos.Forward || (pos.Head == null) != (pos.HeadAt == null) ||
                pos.Head is {} head && (head.Pair != pos.Pair || head.Log != pos.Log || head.RecordEnd != pos.Before || head.RecordStart < 0 || head.RecordStart >= pos.Before) ||
                !Markers(pos.Ended) || !Markers(pos.LiveEnded) || pos.Head == null && pos.Before != 0 && pos.Fault == null ||
                !ValidFailure(pos) || pos.End == null && (pos.Fault == null || pos.Forward != 0) ||
                request.Query.SpanEnd is {} limit && pos.End != null && (pos.End != limit || pos.Forward != limit) ||
                !bounds.TryAdd((pos.Pair,pos.Log),(pos.Before,pos.Forward,pos.Closed))) return false;
        }
        foreach (var key in (request.Prefix ?? []).Concat(request.Anchor).Reverse()) {
            if (!bounds.TryGetValue((key.Pair,key.Log),out var log) || key.RecordStart < log.Lower || key.RecordEnd <= key.RecordStart ||
                key.RecordEnd > log.Forward) return false;
            bounds[(key.Pair,key.Log)] = log with { Lower = key.RecordEnd };
        }
        if (request.Growth is not {} g) return true;
        if (bounds.TryGetValue((g.Pair,g.Log),out var source)) return !source.Closed && g.End > source.Forward;
        return request.Query.Span == null && g.End == null && !string.IsNullOrEmpty(g.Log) && pairs.Any(p => p.Definition.Id == g.Pair && p.CurrentLog == g.Log);
    }
}
