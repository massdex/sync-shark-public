using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Host.Presentation;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

/// <summary>Retains the accepted window and its in-flight first read, never a view or Activity.</summary>
internal sealed class HistoryMemory : AndroidX.Lifecycle.ViewModel
{
    internal (ActivityRequest Request, ActivityRequest Retry, int First, int Top, List<HistoryKey> Above, ActivityPage Page, List<long> Displaced) Reading, ParentReading;
    internal readonly SemaphoreSlim Gate=new(1,1);
    internal IReadOnlyList<PairInfo> Pairs=Array.Empty<PairInfo>();
    internal string Instance;
    private CancellationTokenSource opening;
    private ActivityRequest selection;
    internal Task Pending=Task.CompletedTask;
    internal void Cancel() { opening?.Cancel(); opening?.Dispose(); opening=null; selection=null; Pending=Task.CompletedTask; }
    protected override void OnCleared() { Cancel(); base.OnCleared(); }
    internal void Prepare(ActivityRequest input) {
        if (ActivityReader.SameSelection(Reading.Request ?? Reading.Retry ?? selection,input)) return;
        Cancel(); Reading=default; selection=input; opening=new(); Pending=Open(input,opening.Token);
    }
    private async Task Open(ActivityRequest input,CancellationToken ct) {
        try {
            await Gate.WaitAsync(ct);
            try {
                var result=await Request(input,ct);
                ct.ThrowIfCancellationRequested();
                AcceptPage(input,result,false);
            } finally { Gate.Release(); }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
          catch(JsonException) { if(!ct.IsCancellationRequested) Reading.Retry=input; }
    }
    internal static async Task<ApiResult> Request(ActivityRequest input,CancellationToken ct,Func<JsonElement,Task> progress=null) {
        try { return await new ScreenHost(ct).Request(ScreenHost.Method(nameof(ActivityRequest)),input,progress); }
        catch (Exception ex) when (ex is System.ComponentModel.WarningException or JsonException or InvalidOperationException or System.IO.IOException or UnauthorizedAccessException) {
            return new(ApiResult.Faults.Unavailable,Reason:ex.Message);
        }
    }
    internal void AcceptPage(ActivityRequest sent, ApiResult result, bool retry)
    {
        bool partial = result.Status == ApiResult.Faults.Partial;
        var accepted = result.IsOk() || partial ? ApiExchange.Optional<ActivityPage>(result) : null;
        ref var saved = ref Reading;
        if (accepted == null || sent.Action != ActivityRead.Open && !ActivityReader.AcceptScroll(sent, accepted.Next, saved.Above)) {
            if (saved.Retry?.Action != ActivityRead.Open) saved.Retry = sent;
            return;
        }
        if (sent.Action == ActivityRead.Open) { saved.Above = []; saved.Displaced = []; }
        saved.Page = accepted;
        saved.Request = accepted.Next with { Action = ActivityRead.Newer };
        if (retry || sent.Action == ActivityRead.Open || saved.Retry?.Prefix != null) saved.Retry = null;
        else if (saved.Retry?.Action == ActivityRead.Newer) saved.Retry = saved.Request with { Growth = saved.Retry.Growth };
        if (sent.Action == ActivityRead.Open && partial && result.Reason != null) saved.Retry = sent;
        else if ((partial && saved.Retry == null) || saved.Retry?.Action == ActivityRead.Retry)
            saved.Retry = accepted.Next with { Action = ActivityRead.Retry };
    }
}
