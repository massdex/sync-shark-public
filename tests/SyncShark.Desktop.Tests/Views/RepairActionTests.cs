using System.Windows;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using Massdex.SyncShark.Desktop.ViewModels.Tray;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Home;
using Massdex.SyncShark.Desktop.Views.Runs;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.Views;

public sealed partial class ReviewRegressionTests
{
    /// <summary>Renders every pair action for user and protected scans using the same fixture.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Repair_actions_follow_only_the_displayed_scan(string theme) => wpf.Run(app => {
        var resources=app.Resources.MergedDictionaries; var previous=resources[0];
        resources[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
        try {
            var sample=TestHost.Pair("a","Pair A",@"C:\Pair","/Pair","account");
            foreach (bool cancel in new[]{true,false}) {
                var pair=sample with {Definition=sample.Definition with { Rules=new([],[]) },Phase=nameof(PairPhase.Repairing), CurrentLog="sample",
                    Activity=new(PairActivityKind.ReadBoth,RepairFolder:"Pair"),CanCancelRepair=cancel};
                var host=new ReleasedCommandHost([pair]); var reader=TestHost.CreateHost(); var dispatcher=new SynchronousDispatcher();
                var home=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{});
                var status=new StatusRead(ApiResult.Success,new("sample",ApiWire.Version,["pair.get"],HostInfo.Ready,null,1),[pair]);
                home.ApplyStatus(status,false); home.ShowActivity(true);
                var external=new RecordingExternalActions(); var pairs=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external));
                using var runs=new RunsViewModel(reader,dispatcher,host); _=runs.ApplyPairsAsync([pair],true,requestedPair:pair.Definition.Id);
                using var tray=new TrayViewModel(null,dispatcher,host,()=>{},()=>{},_=>Task.CompletedTask,()=>{});
                tray.ApplyStatus(status,false,true);
                void Picture(FrameworkElement view,string name) {
                    view.UpdateLayout();
                    FolderChangesRenderTests.PictureFile(view,name+(cancel?"-user":"-protected"),theme);
                }
                WithView(new HomeView {DataContext=home},view=>{
                    var button=Buttons(view).Single(b=>b.Command==home.Sync);
                    Assert.Equal(cancel,button.IsEnabled); Assert.Equal(cancel?"Cancel":"Sync Now",button.ToolTip);
                    Picture(view,"Home");
                });
                home.ShowActivity(false);
                WithView(new RunsView {DataContext=runs},view=>{
                    var button=Buttons(view).Single(b=>b.Command==runs.SyncNowCommand);
                    Assert.Equal(cancel,button.IsEnabled); Assert.Equal(cancel?"Cancel":"Repair",button.ToolTip);
                    Picture(view,"Activity");
                });
                WithView(new PairsView {DataContext=pairs},view=>{
                    var button=Buttons(view).Single(b=>b.DataContext is PairInfo && b.ContextMenu!=null);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); var menu=button.ContextMenu!;
                    try {
                        Picture(menu,"Pairs");
                        var item=menu.Items.OfType<MenuItem>().Single(i=>i.Command==pairs.Sync);
                        Assert.Equal(cancel,item.IsEnabled); Assert.Equal(cancel?"Cancel":"Sync Now",item.Header);
                    } finally { menu.IsOpen=false; }
                });
                var root=TrayController.BuildMenu(tray).Items.OfType<MenuItem>().Single(i=>i.HasItems);
                var submenu=new ContextMenu {Style=(Style)app.FindResource("WorkspaceMenu")};
                while(root.Items.Count!=0) {var item=root.Items[0]; root.Items.RemoveAt(0); submenu.Items.Add(item);}
                try {
                    submenu.IsOpen=true; Picture(submenu,"Tray");
                    var item=submenu.Items.OfType<MenuItem>().Single(i=>i.Command==tray.SyncNowPair);
                    Assert.Equal(cancel,item.IsEnabled); Assert.Equal(cancel?"Cancel":"Repair",item.Header);
                } finally { submenu.IsOpen=false; }
            }
        } finally {resources[0]=previous;}
    });
}
