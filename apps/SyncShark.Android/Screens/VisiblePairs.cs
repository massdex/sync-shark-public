using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

/// <summary>Supplies the visible shell and its notices with one current pair snapshot.</summary>
internal sealed class VisiblePairs(ScreenActivity ui)
{
    private CancellationTokenSource source;
    internal IReadOnlyList<PairInfo> Items { get; private set; }
    internal string Instance { get; private set; }
    internal bool Failed { get; private set; }
    internal long? Generation { get; private set; }
    internal void Stop()
    {
        source?.Cancel(); source?.Dispose(); source = null;
    }
    internal void Refresh()
    {
        Stop(); Failed = false;
        source = CancellationTokenSource.CreateLinkedTokenSource(ui.Token);
        var token = source.Token;
        ui.Run(() => Observe(token), token);
    }
    private async Task Observe(CancellationToken token)
    {
        var host = new ScreenHost(token);
        try {
            var info = ScreenHost.Value<HostInfo>(await host.Call(ScreenHost.Method(CommandKeys.Status), new Empty()));
            var generation = info.Generation;
            while (true) {
                var pairs = await host.Rows<PairInfo>(ScreenHost.Method(CommandKeys.PairsList), after => new PageFrom(after));
                token.ThrowIfCancellationRequested();
                Instance=info.Instance;
                Items = pairs;
                Generation = generation;
                ui.PairsChanged();
                var wake = ScreenHost.Value<Wake>(await host.Call(ScreenHost.Method(CommandKeys.HostWatch), new Watch(generation)));
                generation = wake.Generation;
            }
        } finally {
            if (!token.IsCancellationRequested) { Items = null; Generation = null; Failed = true; ui.PairsChanged(); }
        }
    }
}
