using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.Views.Home;
using R = Massdex.SyncShark.Desktop.Tests.ViewModels.HomeRefreshTests;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Renders each Home refresh phase with synthetic pairs, and records what each panel shows beside the picture.</summary>
[Collection(nameof(WpfCollection))]
public sealed class HomeRefreshRenderTests(WpfTestApp wpf)
{
    /// <summary>Rendering each Home refresh phase in both themes produces the recorded panel text and picture.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Home_refresh_phases_render(string theme) => wpf.Run(app => {
        var resources=app.Resources.MergedDictionaries; var previous=resources[0]; var context=SynchronizationContext.Current;
        resources[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
        var lines=new List<string>();
        try {
            Phase("r1-first-load",rig=>{ rig.ListGate=_=>new TaskCompletionSource<ApiResult>().Task; Gate(rig); rig.Show(); });
            Phase("r1b-first-load-prefix",rig=>{ rig.Pages["old"]=_=>new TaskCompletionSource<ApiResult>().Task; Gate(rig); rig.Show(); });
            Phase("r2-pair-switch",rig=>{ rig.Show(); rig.ListGate=_=>new TaskCompletionSource<ApiResult>().Task; Gate(rig); rig.Home.SelectedPairId="b"; },twoPairs:true);
            // The pair changes while a read with held counts is still pending.
            Phase("r2b-pair-switch-during-held-read",rig=>{ rig.Show(); rig.Pages["old"]=_=>new TaskCompletionSource<ApiResult>().Task; Gate(rig); rig.Home.Show=ActivityFilter.AllActivity;
                rig.ListGate=_=>new TaskCompletionSource<ApiResult>().Task; rig.Home.SelectedPairId="b"; },twoPairs:true);
            Phase("r3-period",rig=>{ rig.Show(); rig.ListGate=_=>new TaskCompletionSource<ApiResult>().Task; Gate(rig); rig.Home.Period=ActivityFilter.SevenDays; });
            Phase("r4-show",rig=>{ rig.Show(); rig.Pages["old"]=_=>new TaskCompletionSource<ApiResult>().Task; Gate(rig); rig.Home.Show=ActivityFilter.AllActivity; });
            Phase("r5a-new-log-request-held",rig=>{ rig.Show(); rig.ListGate=_=>new TaskCompletionSource<ApiResult>().Task; Gate(rig); NewLog(rig); });
            // A 740-DIP window less the default 196-DIP sidebar.
            Phase("r5a-new-log-request-held-740",rig=>{ rig.Show(); rig.ListGate=_=>new TaskCompletionSource<ApiResult>().Task; Gate(rig); NewLog(rig); },width:544);
            Phase("r5b-new-log-prefix-read",rig=>{ rig.Show(); rig.Pages["cur"]=_=>new TaskCompletionSource<ApiResult>().Task; Gate(rig); NewLog(rig); });
            Phase("r5c-capacity-grow",rig=>{ rig.Show(); rig.Pages["old"]=_=>new TaskCompletionSource<ApiResult>().Task; Gate(rig); rig.Home.PreviewCapacity=rig.Home.Recent.Count+4; });
            Phase("r6a-partial",rig=>{ rig.Show(); rig.Pages["old"]=R.Unreadable; NewLog(rig); });
            Phase("r6b-recovered",rig=>{ rig.Show(); rig.Pages["old"]=R.Unreadable; NewLog(rig); rig.Pages["old"]=R.Log(8,0); rig.Status(rig.A); });
            Phase("r7a-live-append",rig=>{ rig.Show(); rig.Append("cur",2,1,400); });
            Phase("r7b-filtered-append",rig=>{ rig.Home.Show=ActivityFilter.Runs; rig.Show(); rig.Append("cur",2,1,400); });
            Phase("r8-command-refresh",rig=>{ rig.Show(); Gate(rig); _=rig.Home.Notices.Retry.ExecuteAsync(rig.Home.Notices.ActivityRows[0].Target); });
            TailFault("r9a-tail-fault",false); TailFault("r9b-after-status-read",true);
        } finally { resources[0]=previous; SynchronizationContext.SetSynchronizationContext(context); }
        if(Directory() is {} directory) File.WriteAllLines(Path.Combine(directory,$"Home-refresh-{theme}.txt"),lines);
        Assert.Equal(Expected,lines);

        static void Gate(R.Rig rig) => rig.Host.BeforeItems=(_,_)=>new TaskCompletionSource().Task;
        static void NewLog(R.Rig rig) {
            rig.Logs=["cur2","cur","old"]; rig.Pages.TryAdd("cur2",R.Log(1,200));
            rig.A=rig.A with {CurrentLog="cur2"}; rig.Status(rig.A);
        }
        void Phase(string name,Action<R.Rig> steps,bool twoPairs=false,double width=840) {
            var rig=new R.Rig(twoPairs:twoPairs); rig.Pages["cur"]=R.Log(2,100); rig.Pages["old"]=R.Log(8,0); rig.Pages["bcur"]=R.Log(3,500);
            rig.Commands.Items("a").Add(TestHost.Notice("Retry later","Notes/one.txt",null)); rig.Commands.Items("a").Add(TestHost.Notice("Retry later","Notes/two.txt",null));
            if(twoPairs) rig.Commands.Items("b").Add(TestHost.Notice("Retry later","Archive/three.txt",null));
            var view=Layout(rig.Home,width); steps(rig); Render(name,view,rig.Home); rig.Home.ShowActivity(false); rig.Home.StopHistory();
        }
        // R9 needs the real status listener and the live watch that re-follows Home's logs.
        void TailFault(string name,bool afterStatus) {
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var rig=new R.Rig(); rig.Pages["cur"]=R.Log(2,100); rig.Pages["old"]=R.Log(8,0);
            rig.Commands.Items("a").Add(TestHost.Notice("Retry later","Notes/one.txt",null));
            using var live=new LiveHost(); var wire=rig.Host;
            rig.Reader.StatusHook=_=>Task.FromResult(new StatusRead(new(ApiResult.Ok),R.Peer,live.ReadPairs(rig.Host.Pairs.ToArray())));
            using var shell=new ShellViewModel(rig.Reader,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),live);
            _=shell.RefreshAsync(); var home=(HomeViewModel)shell.CurrentViewModel!; var view=Layout(home); shell.WindowShown(true);
            // Home's tail loses its log once, wherever it is registered, and a status change wakes the listener.
            var lost=new TaskCompletionSource<ApiResult>(); var faulted=false; var unavailable=new ApiResult(ApiResult.Ok,new Wake(1,null,false));
            wire.WatchLog=(q,_)=>q.Log==null ? Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(2,null,false){LastStatusChange=2})) : !faulted && (faulted=true) ? Task.FromResult(unavailable) : lost.Task;
            var changed=live.WatchDisplays(wire,rig.Reader,1,null,limit.Token).GetAwaiter().GetResult();
            if(!faulted && rig.Tails.TryGetValue("cur",out var tail)) { faulted=true; tail.SetResult(unavailable); }
            if(afterStatus) {
                rig.Pages["old"]=_=>new TaskCompletionSource<ApiResult>().Task;
                changed!();
                var first=true; var after=new TaskCompletionSource<ApiResult>();
                wire.WatchLog=(q,_)=>{ if(q.Log=="cur" && first) { first=false; return Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(2,4,true))); } return after.Task; };
                rig.Pages["cur"]=q=>Task.FromResult(q.After==0 ? R.Lines(q,2,100) : new ApiResult(ApiResult.Ok,new LinePage(R.Uploads(2,300),4,null)));
                _=live.WatchDisplays(wire,rig.Reader,2,null,limit.Token);
            }
            Render(name,view,home); limit.Cancel(); shell.WindowShown(false); home.StopHistory();
        }
        HomeView Layout(HomeViewModel home,double width=840) {
            var view=new HomeView {DataContext=home,Width=width,Height=600,Background=(Brush)app.FindResource("Canvas"),Foreground=(Brush)app.FindResource("Ink")};
            view.Measure(new Size(view.Width,view.Height)); view.Arrange(new Rect(0,0,view.Width,view.Height)); view.UpdateLayout();
            return view;
        }
        void Render(string name,HomeView view,HomeViewModel home) {
            view.Measure(new Size(view.Width,view.Height)); view.Arrange(new Rect(0,0,view.Width,view.Height)); view.UpdateLayout();
            bool Loader(DependencyObject parent) => parent is ListBox {Tag:true,Items.Count:0} || parent is Control {Template:{} t} c && t==app.FindResource("LoadingRows") && c.IsVisible
                || Enumerable.Range(0,VisualTreeHelper.GetChildrenCount(parent)).Any(i=>Loader(VisualTreeHelper.GetChild(parent,i)));
            // The header's compact fin loader: an indeterminate bar with nothing collapsed above it.
            static bool Shown(DependencyObject? d) { for(; d!=null; d=VisualTreeHelper.GetParent(d)) if(d is UIElement {Visibility:not Visibility.Visible}) return false; return true; }
            bool Held(DependencyObject parent) => parent is ProgressBar {IsIndeterminate:true} bar && Shown(bar)
                || Enumerable.Range(0,VisualTreeHelper.GetChildrenCount(parent)).Any(i=>Held(VisualTreeHelper.GetChild(parent,i)));
            var notices=(ListBox)view.FindName("NoticeList"); var recent=(ListBox)view.FindName("RecentList");
            lines.Add($"{name}: changesLoader={home.LoadingCounts} heldLoader={Held(view)} recentLoader={Loader(recent)} noticesLoader={Loader(notices)} counts={string.Join("/",home.Counts.Select(c=>c.Count))}"
                +$" partial={home.PartialStatus ?? "-"} capacity={home.PreviewCapacity} recent=[{string.Join(",",R.Titles(home))}]"
                +$" notices=[{string.Join(",",home.Notices.ActivityRows.Select(r=>r.Target.PairId+":"+r.Title))}] noticeError={home.Notices.ReadError ?? "-"}");
            if(Directory() is not {} directory) return;
            var bitmap=new RenderTargetBitmap((int)view.Width,(int)view.Height,96,96,PixelFormats.Pbgra32); bitmap.Render(view);
            var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream=File.Create(Path.Combine(directory,$"Home-{theme}-{name}.png")); png.Save(stream);
        }
    });

    // What each panel shows in each phase on this build; the released build is checked against its own record, not against these.
    private static readonly string[] Expected = [
        "r1-first-load: changesLoader=True heldLoader=False recentLoader=True noticesLoader=True counts=0/0/0/0 partial=- capacity=5 recent=[] notices=[] noticeError=-",
        "r1b-first-load-prefix: changesLoader=False heldLoader=False recentLoader=False noticesLoader=True counts=2/0/0/0 partial=- capacity=5 recent=[file101.txt,file100.txt] notices=[] noticeError=-",
        "r2-pair-switch: changesLoader=True heldLoader=False recentLoader=True noticesLoader=True counts=0/0/0/0 partial=- capacity=5 recent=[] notices=[] noticeError=-",
        "r2b-pair-switch-during-held-read: changesLoader=True heldLoader=False recentLoader=True noticesLoader=True counts=0/0/0/0 partial=- capacity=5 recent=[] notices=[] noticeError=-",
        "r3-period: changesLoader=True heldLoader=False recentLoader=True noticesLoader=False counts=0/0/0/0 partial=- capacity=5 recent=[] notices=[a:one.txt,a:two.txt] noticeError=-",
        "r4-show: changesLoader=False heldLoader=True recentLoader=False noticesLoader=False counts=10/0/0/0 partial=- capacity=5 recent=[file101.txt,file100.txt] notices=[a:one.txt,a:two.txt] noticeError=-",
        "r5a-new-log-request-held: changesLoader=False heldLoader=True recentLoader=False noticesLoader=False counts=10/0/0/0 partial=- capacity=5 recent=[file101.txt,file100.txt,file7.txt,file6.txt,file5.txt] notices=[a:one.txt,a:two.txt] noticeError=-",
        "r5a-new-log-request-held-740: changesLoader=False heldLoader=True recentLoader=False noticesLoader=False counts=10/0/0/0 partial=- capacity=5 recent=[file101.txt,file100.txt,file7.txt,file6.txt,file5.txt] notices=[a:one.txt,a:two.txt] noticeError=-",
        "r5b-new-log-prefix-read: changesLoader=False heldLoader=True recentLoader=False noticesLoader=False counts=10/0/0/0 partial=- capacity=5 recent=[file101.txt,file100.txt,file7.txt,file6.txt,file5.txt] notices=[a:one.txt,a:two.txt] noticeError=-",
        "r5c-capacity-grow: changesLoader=False heldLoader=True recentLoader=False noticesLoader=False counts=10/0/0/0 partial=- capacity=9 recent=[file101.txt,file100.txt,file7.txt,file6.txt,file5.txt] notices=[a:one.txt,a:two.txt] noticeError=-",
        "r6a-partial: changesLoader=False heldLoader=False recentLoader=False noticesLoader=False counts=10/0/0/0 partial=partial capacity=5 recent=[file101.txt,file100.txt,file7.txt,file6.txt,file5.txt] notices=[a:one.txt,a:two.txt] noticeError=-",
        "r6b-recovered: changesLoader=False heldLoader=False recentLoader=False noticesLoader=False counts=11/0/0/0 partial=- capacity=5 recent=[file200.txt,file101.txt,file100.txt,file7.txt,file6.txt] notices=[a:one.txt,a:two.txt] noticeError=-",
        "r7a-live-append: changesLoader=False heldLoader=False recentLoader=False noticesLoader=False counts=11/0/0/0 partial=- capacity=5 recent=[file400.txt,file101.txt,file100.txt,file7.txt,file6.txt] notices=[a:one.txt,a:two.txt] noticeError=-",
        "r7b-filtered-append: changesLoader=False heldLoader=False recentLoader=False noticesLoader=False counts=11/0/0/0 partial=- capacity=5 recent=[] notices=[a:one.txt,a:two.txt] noticeError=-",
        "r8-command-refresh: changesLoader=False heldLoader=False recentLoader=False noticesLoader=False counts=10/0/0/0 partial=- capacity=5 recent=[file101.txt,file100.txt,file7.txt,file6.txt,file5.txt] notices=[a:one.txt,a:two.txt] noticeError=-",
        "r9a-tail-fault: changesLoader=False heldLoader=False recentLoader=False noticesLoader=False counts=10/0/0/0 partial=partial capacity=5 recent=[file101.txt,file100.txt,file7.txt,file6.txt,file5.txt] notices=[] noticeError=Could not refresh notices: Sync Shark can't be used by this Desktop. Try again.",
        "r9b-after-status-read: changesLoader=False heldLoader=False recentLoader=False noticesLoader=False counts=12/0/0/0 partial=- capacity=5 recent=[file301.txt,file300.txt,file101.txt,file100.txt,file7.txt] notices=[] noticeError=Could not refresh notices: Sync Shark can't be used by this Desktop. Try again."
    ];

    private static string? Directory() => Environment.GetEnvironmentVariable("SYNC_SHARK_HOME_SCREENSHOTS");
}
