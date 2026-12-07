using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.Home;

public sealed partial class HomeViewModel
{
    private (string Instance,string Pair,string Log)? target;
    private CancellationTokenSource? session;
    private string? legacy;
    internal Func<string,string,Func<PairInfo?,bool>,CancellationToken,Task<ApiResult>>? SampleActivity { get; init; }
    private long? failedGeneration;
    private bool shownHome, recovering;
    private PairActivityKind? displayedKind;
    private (string? Pair,PairActivityKind? Kind,TrayState Coarse,string? Error) announcement;
    internal object Announcement=>announcement;
    private void Announce(PairActivityKind? kind) {
        var next=(Selected?.Definition.Id,kind,Coarse,Selected?.ProblemText);
        if(next!=announcement) { announcement=next; OnPropertyChanged(nameof(Announcement)); }
    }
    private HomeActivityCard? card;
    public HomeActivityCard? Card { get=>card; private set {
        var old=card; if(!SetProperty(ref card,value)) return;
        if(old?.Headline!=value?.Headline) OnPropertyChanged(nameof(PairState));
        if(old?.Mark!=value?.Mark) OnPropertyChanged(nameof(State));
    } }
    internal void ShowActivity(bool shown) { shownHome=shown; UpdateActivity(); }
    private void UpdateActivity() {
        var instance=status.Host?.Instance;
        if(legacy!=instance) legacy=null;
        (string Instance,string Pair,string Log)? next=shownHome && !starting && status.Reply.IsOk() && status.Host is {State:HostInfo.Ready,Version:ApiWire.Version}
            && Selected is {Running:true,CurrentLog:{} log,Definition.Enabled:true,Definition.Rules.Paused:false,Definition.LastError:null,ProblemText:null} p
            && instance!=null && p.Phase!="DiskFull" ? (instance,p.Definition.Id,log) : null;
        if(next!=target) { target=next; failedGeneration=null; session?.Cancel(); Card=null; displayedKind=null;
            if(next!=null && Selected?.Activity is {} seed) {
                Card=HomeActivityCard.From(seed,Selected,DateTimeOffset.UtcNow); displayedKind=seed.Kind;
            } }
        Announce(next==null?null:displayedKind);
        if(next==null || legacy==instance || recovering || failedGeneration==status.Host!.Generation || session!=null || SampleActivity==null) return;
        session=new(); _=RunActivity(next.Value,session);
    }
    private async Task RunActivity((string Instance,string Pair,string Log) key,CancellationTokenSource owner) {
        bool failed=false,stale=false;
        bool Display(PairInfo? row) {
            if(owner.IsCancellationRequested || target!=key || Selected is not {} selected) return false;
            if(row==null) { Card=new(DesktopText.Get("HomeLiveUnavailable"),Coarse); return true; }
            if(row.Definition.Id!=key.Pair || !row.Running || (row.CurrentLog!=key.Log && !(row.CurrentLog==null && row.Activity==null)) || !row.Definition.Enabled || row.Definition.Rules.Paused || row.Definition.LastError!=null || row.Phase=="DiskFull") {
                Card=null; stale=true; return false;
            }
            if(row.Activity==null) { legacy=key.Instance; Card=null; return false; }
            Card=HomeActivityCard.From(row.Activity,selected with {Definition=row.Definition},DateTimeOffset.UtcNow); displayedKind=row.Activity.Kind; Announce(displayedKind); return true;
        }
        try { var result=await SampleActivity!(key.Instance,key.Pair,Display,owner.Token); failed=!result.IsOk(); }
        catch(Exception e) when(e is OperationCanceledException or IOException or TimeoutException or InvalidDataException or System.Text.Json.JsonException) { failed=true; }
        finally {
            var cancelled=owner.IsCancellationRequested; session=null; owner.Dispose();
            if(cancelled) UpdateActivity();
            else if(failed || stale) { if(failed) Card=new(DesktopText.Get("HomeLiveUnavailable"),Coarse); failedGeneration=status.Host?.Generation; recovering=true;
                try { (reader as LiveHost)?.RecoverActivity(); } finally { recovering=false; }
             }
        }
    }
}
