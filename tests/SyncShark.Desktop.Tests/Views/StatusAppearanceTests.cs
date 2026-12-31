using System.Windows.Media;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.Views.Home;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.Views;

public sealed partial class ReviewRegressionTests
{
    public static TheoryData<TrayState,string,string> StatusExamples => new() {
        {TrayState.Watching,"#FF2E8B57","check"}, {TrayState.Working,"#FFE8BC74","sync"},
        {TrayState.Waiting,"#FFFF4500","history"}, {TrayState.NeedsAttention,"#FFB22222","attention"},
        {TrayState.Refused,"#FFB22222","attention"}, {TrayState.Paused,"#FF808080","pause"},
        {TrayState.Off,"#FF808080","info"}, {TrayState.Starting,"#FF808080","sync"},
        {TrayState.Updating,"#FF808080","sync"}, {TrayState.Unreachable,"#FFB22222","attention"}
    };

    [Fact]
    public void Every_file_group_and_status_has_drawable_geometry()
    {
        using var catalog = EmbeddedJson.Load(typeof(EmbeddedJson).Assembly, "SyncShark.GlyphPaths.json");
        foreach (var group in Enum.GetValues<FileGroup>())
        {
            var path = GlyphPaths.For(group);
            Assert.Equal(catalog.RootElement.GetProperty(group.ToString()).GetString(), path);
            Assert.False(Geometry.Parse(path).Bounds.IsEmpty, group.ToString());
        }
        foreach (var state in Enum.GetValues<TrayState>())
        {
            var path = GlyphPaths.For(state);
            Assert.Equal(catalog.RootElement.GetProperty(PairStateMapper.Glyph(state)).GetString(), path);
            Assert.False(Geometry.Parse(path).Bounds.IsEmpty, state.ToString());
        }
        foreach (var sign in typeof(GlyphPaths).GetProperties().Where(p => p.PropertyType == typeof(string)))
            Assert.False(Geometry.Parse((string)sign.GetValue(null)!).Bounds.IsEmpty, sign.Name);
    }

    [Theory, MemberData(nameof(StatusExamples))]
    public void Tray_home_and_fins_agree(TrayState state,string colour,string badge) => wpf.Run(app => {
        var key=nameof(StatusIconStyle); var prior=app.Resources[key];
        try { WithView(new HomeView { DataContext=StatusHome(state) }, view => {
            var headline=(TextBlock)view.FindName("LiveHeadline"); var mark=(ContentPresenter)((DockPanel)((StackPanel)((DockPanel)headline.Parent).Parent).Parent).Children[0];
            Assert.Equal(state,mark.Content); Assert.Same(app.FindResource("StatusMark"),mark.ContentTemplate);
            var fin=(System.Windows.Shapes.Path)mark.ContentTemplate.FindName("Fin",mark);
            var symbol=(CommandGlyph)mark.ContentTemplate.FindName("Symbol",mark);
            Assert.Equal(badge,symbol.IconName);
            int[]? unbadged=null;
            foreach(var mode in new[]{StatusIconStyle.Colour,StatusIconStyle.Symbol,StatusIconStyle.Combined}) {
                app.Resources[key]=mode; view.UpdateLayout();
                var expected=mode==StatusIconStyle.Symbol ? ((SolidColorBrush)view.FindResource("Ink")).Color.ToString() : colour;
                Assert.Equal(expected,fin.Fill.ToString());
                var corner=(Border)mark.ContentTemplate.FindName("Corner",mark);
                Assert.Equal(mode!=StatusIconStyle.Colour,corner.IsVisible);
                using var factory=new TrayIconFactory(); using var bitmap=factory.Get(state).ToBitmap();
                var pixels=(from y in Enumerable.Range(0,bitmap.Height) from x in Enumerable.Range(0,bitmap.Width) select bitmap.GetPixel(x,y).ToArgb()).ToArray();
                Assert.Contains(System.Drawing.ColorTranslator.FromHtml(expected.Remove(1,2)).ToArgb(),pixels);
                if(unbadged==null) unbadged=pixels; else Assert.False(unbadged.SequenceEqual(pixels));
            }
        }); } finally { if(prior==null) app.Resources.Remove(key); else app.Resources[key]=prior; }
    });

    /// <summary>The tray icon is drawn again at the size of another scaling, and kept for the scaling it was drawn for.</summary>
    [Fact]
    public void The_tray_icon_follows_the_scaling() => wpf.Run(_ => {
        using var factory=new TrayIconFactory();
        foreach(var (scale,width) in new[]{(1.0,16),(1.5,24),(2.0,32)}) {
            var icon=factory.Get(TrayState.Working,scale);
            Assert.Equal((width,width),(icon.Width,icon.Height)); Assert.Same(icon,factory.Get(TrayState.Working,scale));
        }
    });

    private static HomeViewModel StatusHome(TrayState state)
    {
        var p=TestHost.Pair("pair","Pair A",@"C:\Pair","/Pair","account");
        p=p with { Definition=p.Definition with {Rules=p.Definition.Rules with {FirstSyncs=[],Paused=state==TrayState.Paused}},
            CurrentLog="run", Phase=state==TrayState.Working?"Acting":"Idle", Notices=state==TrayState.NeedsAttention?1:0,
            Activity=state switch { TrayState.Working=>new(PairActivityKind.Upload,Side.Local,Side.Remote,"Reports/Example.txt","Reports/Example.txt",BytesDone:32,BytesTotal:128),
                TrayState.Waiting=>new(PairActivityKind.WaitForRetry), _=>new(PairActivityKind.Idle) } };
        var host=new ReleasedCommandHost(state==TrayState.Off?[]:[p]);
        if(state==TrayState.NeedsAttention) host.Items(p.Definition.Id).Add(TestHost.Notice("Example notice",null,null));
        var vm=new HomeViewModel(host,_ => Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions());
        vm.ApplyStatus(new(new(state==TrayState.Unreachable?ApiResult.Unavailable:ApiResult.Ok),new("peer",1,["pair.get"],state==TrayState.Refused?ApiResult.Refused:HostInfo.Ready,null,1),[p],state==TrayState.Updating),state==TrayState.Starting);
        vm.ShowActivity(state!=TrayState.Updating); return vm;
    }
}
