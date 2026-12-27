using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;
using ScreenHost = SyncShark.Android.Screens.ScreenHost;

namespace SyncShark.Android.Runtime;

/// <summary>One service observation feeds both the foreground notification and the visible screens.</summary>
internal sealed class SyncStatus
{
    private CancellationTokenSource? source;
    internal event Action<Exception?>? Changed;
    internal IReadOnlyList<PairInfo>? Items { get; private set; }
    internal string? Instance { get; private set; }
    internal long? Generation { get; private set; }
    internal TrayState State { get; private set; } = TrayState.Starting;
    internal bool Failed => Items == null && State is TrayState.Unreachable or TrayState.Refused;

    internal void Stop()
    {
        source?.Cancel(); source?.Dispose(); source = null;
    }

    internal void Starting() => (Items, Generation, State) = (null, null, TrayState.Starting);

    /// <summary>Reads the pairs anew. While the host waits for storage it can give none, and those read before are not the present ones: the status is then as at a start.</summary>
    internal async void Refresh()
    {
        Stop();
        if (SyncService.StorageReason != null) { Starting(); Changed?.Invoke(null); return; }
        if (Failed) Starting(); // The failure was the last read's: a release that goes through during this one must not start it again.
        source = new CancellationTokenSource();
        await Observe(new ScreenHost(source.Token), source.Token);
    }

    internal async Task Observe(ScreenHost host, CancellationToken token)
    {
        Task<List<PairInfo>> Rows(bool light) => host.Rows<PairInfo>(ScreenHost.Method(CommandKeys.PairsList), after => new PageFrom(after, light));
        try {
            var info = ScreenHost.Value<HostInfo>(await host.Call(ScreenHost.Method(CommandKeys.Status), new Empty()));
            if (info.State == ApiResult.Refused) { Publish(null, null, TrayState.Refused); return; }
            var full = info.Generation;
            IReadOnlyList<PairInfo> rows = await Rows(false);
            var cursor = full;
            while (true) {
                Publish(rows, cursor, PairStateMapper.Map(rows), instance: info.Instance);
                var wake = ScreenHost.Value<Wake>(await host.Call(ScreenHost.Method(CommandKeys.HostWatch), new Watch(cursor) { FollowActivity = true }));
                token.ThrowIfCancellationRequested();
                cursor = wake.Generation;
                if (PairStatusUpdates.NeedsFullStatus(wake, full)) {
                    // A change during the list must still wake the next watch.
                    full = cursor;
                    rows = await Rows(false);
                } else rows = wake.LivePairs is {} live ? PairStatusUpdates.MergeLive(rows, live)
                    : PairStatusUpdates.MergeLight(rows, await Rows(true));
            }
        } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is System.ComponentModel.WarningException or System.Text.Json.JsonException
                                     or InvalidOperationException or System.IO.IOException or UnauthorizedAccessException) {
            if (token.IsCancellationRequested) return;
            Publish(null, null, TrayState.Unreachable, error);
        }

        void Publish(IReadOnlyList<PairInfo>? items, long? generation, TrayState state, Exception? error = null, string? instance = null)
        {
            token.ThrowIfCancellationRequested();
            if (items != null) Instance = instance;
            Items = items; Generation = generation; State = state;
            Changed?.Invoke(error);
        }
    }
}
