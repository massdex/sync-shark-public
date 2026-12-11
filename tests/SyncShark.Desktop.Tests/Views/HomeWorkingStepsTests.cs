using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.Views.Home;
using SyncShark.Core.Contracts;
using K = SyncShark.Core.Contracts.PairActivityKind;

namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed class HomeWorkingStepsTests(WpfTestApp wpf)
{
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Home_renders_the_observed_detail_of_each_working_step(string theme) => wpf.Run(app => {
        var resources=app.Resources.MergedDictionaries; var previous=resources[0];
        resources[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
        try {
            Render("pc",new(K.ReadLocal,ReadPath:"Notes/Budget.txt",ItemCount:48),"Checking PC changes: 48 items","Item: Notes/Budget.txt");
            Render("dropbox",new(K.CheckRemote,ReadPath:"Reports/April.pdf",DropboxPage:3),"Checking Dropbox changes: page 3","Item: Reports/April.pdf");
            Render("compare",new(K.Compare,ReadPath:"Images/Cover.png",ItemCount:18),"Comparing 18 items","Item: Images/Cover.png");
            Render("plan",new(K.Apply,PlannedChanges:12,ProcessedChanges:0),"Applying 12 changes","0 of 12 processed");
            Render("apply",new(K.Upload,Side.Local,Side.Remote,"Notes/Plan.txt","Notes/Plan.txt",8,3,512,1024,PlannedChanges:12,ProcessedChanges:2),"Applying 12 changes","Uploading Plan.txt","Notes/Plan.txt","3 of 8","2 of 12 processed","512");
            Render("save",new(K.Record,WritePath:"Notes/Plan.txt",ItemCount:7),"Saving 7 results","Item: Notes/Plan.txt");
            Render("wait",new(K.WaitForDropbox,ReadPath:"Contracts/Offer.pdf",RetryAtUtc:DateTimeOffset.UtcNow.AddMinutes(1)),"Waiting: Dropbox rate limit","Retry in","Contracts/Offer.pdf");
            Render("repair",new(K.ReadBoth,ReadPath:"Documents/Archive",ItemCount:64,DropboxPage:4,RepairFolder:"Documents"),"Repairing Documents","64 items","page 4","Item: Documents/Archive");
            Render("all",new(K.ReadFile,ReadPath:"Notes/Plan.txt"),"Pair A","Reading Plan.txt","Pair B","Reading Archive.txt");
        } finally { resources[0]=previous; }

        void Render(string step,PairActivityInfo activity,params string[] details) {
            var pair=TestHost.Pair("a","Pair A",@"C:\Pair","/Pair","account") with {CurrentLog="sample",Activity=activity};
            var second=pair with {Definition=pair.Definition with {Id="b",Name="Pair B"},Activity=new(K.ReadFile,ReadPath:"Archive.txt")};
            PairInfo[] pairs=step=="all" ? [pair,second] : [pair];
            var home=new HomeViewModel(new ReleasedCommandHost(pairs),_ => Task.CompletedTask,_=>{},_=>{});
            home.ApplyStatus(new(new(ApiResult.Ok),new("sample",ApiWire.Version,["pair.get"],HostInfo.Ready,null,1),pairs),false);
            if(step=="all") home.SelectedPairId=string.Empty;
            home.ShowActivity(true);
            var view=new HomeView {DataContext=home,Width=840,Height=600,Background=(Brush)app.FindResource("Canvas"),Foreground=(Brush)app.FindResource("Ink")};
            view.Measure(new Size(view.Width,view.Height)); view.Arrange(new Rect(0,0,view.Width,view.Height)); view.UpdateLayout();
            var text=string.Join("\n",VisibleText(view));
            foreach(var detail in details) Assert.Contains(detail,text);
            if(Environment.GetEnvironmentVariable("SYNC_SHARK_HOME_SCREENSHOTS") is {} directory) {
                var bitmap=new RenderTargetBitmap((int)view.Width,(int)view.Height,96,96,PixelFormats.Pbgra32); bitmap.Render(view);
                var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream=File.Create(Path.Combine(directory,$"Home-{theme}-{step}.png")); png.Save(stream);
            }
            home.ShowActivity(false); home.StopHistory();
        }
    });

    private static IEnumerable<string> VisibleText(DependencyObject parent) {
        if(parent is UIElement {Visibility:not Visibility.Visible}) yield break;
        if(parent is TextBlock block) yield return block.Text;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            foreach(var text in VisibleText(VisualTreeHelper.GetChild(parent,i))) yield return text;
    }
}
