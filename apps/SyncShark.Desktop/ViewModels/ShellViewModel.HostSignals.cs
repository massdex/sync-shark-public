using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.ViewModels;

public sealed partial class ShellViewModel
{
    private void ListenToHost() {
        releaseHost.Changed+=OnReleasedChanged; _host.HostChanged+=OnHostChanged;
        if(releaseHost is LiveHost live) live.ActivityChanged+=OnActivity;
    }
    private void StopListeningToHost() {
        releaseHost.Changed-=OnReleasedChanged; _host.HostChanged-=OnHostChanged;
        if(releaseHost is LiveHost live) live.ActivityChanged-=OnActivity;
    }
    private void OnActivity(IReadOnlyList<PairInfo> rows,string? error,CancellationToken ct) => _dispatcher.Invoke(()=>{
        if(ct.IsCancellationRequested || !_hostUsable) return;
        BannerText=error ?? lastStatus.Host?.Reason;
        if(error!=null) return;
        var repairChanged=lastStatus.Pairs.Zip(rows).Any(x=>(x.First.Activity?.RepairFolder==null)!=(x.Second.Activity?.RepairFolder==null));
        lastStatus=lastStatus with { Pairs=rows };
        if(repairChanged && CurrentViewModel==PairsPage) PairsPage.Refresh();
        if(repairChanged && CurrentViewModel==Runs) _=Runs.ApplyPairsAsync(ScopedPairs,!IsStarting);
        if(CurrentViewModel==homePage) homePage.RefreshActivity();
        Tray.RefreshActivity(lastStatus,IsStarting,ScopedPairs);
    });

    private void OnReleasedChanged() => _dispatcher.Invoke(() => _ = RefreshAsync());

    private void OnHostChanged(object? sender, EventArgs e)
    {
        OnReleasedChanged();
    }
}
