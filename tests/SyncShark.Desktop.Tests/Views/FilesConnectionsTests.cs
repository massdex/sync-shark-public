using System.Windows;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.Tests.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using Massdex.SyncShark.Desktop.ViewModels.Files;
using Massdex.SyncShark.Desktop.Views.Connections;
using Massdex.SyncShark.Desktop.Views.Files;

namespace Massdex.SyncShark.Desktop.Tests.Views;

public sealed partial class ReviewRegressionTests
{
    [Fact] public void File_headers_and_filter_share_order_and_cloud_returns_to_accounts() => wpf.Run(_ => {
        var source = new FilesReadTests.Source { Accounts=[new("account","Account A",0,100,Provider:"dropbox")], Children = [new("File 2.txt",false,12,2),new("File 10.txt",false,2,1)] };
        var actions = new RecordingExternalActions(); var accounts = new ConnectionsViewModel(source,actions);
        accounts.LoadAccounts().GetAwaiter().GetResult();
        FilesViewModel vm = null!; vm = new(source,accounts,actions,()=>{},()=>vm.Scope("")); vm.Scope("account"); vm.SetVisible(true);
        try { WithView(new FilesView {DataContext=vm}, view => {
            Button Header(string key) => Buttons(view).Single(b=>b.IsVisible && Equals(b.CommandParameter,key));
            void Click(Button b) => b.Command.Execute(b.CommandParameter);
            Assert.Equal("File 2.txt",vm.Rows[0].Name); Assert.Equal("Name ↑",Header("Name").Content); Click(Header("Size"));
            Assert.Equal("File 10.txt",vm.Rows[0].Name); Assert.Equal("Size ↑",Header("Size").Content);
            Click(Header("Size")); Assert.Equal("File 2.txt",vm.Rows[0].Name); Assert.Equal("Size ↓",Header("Size").Content);
            vm.SortKey="Modified"; Assert.Equal("Modified ↓",Header("Modified").Content); Assert.Equal("Size",Header("Size").Content);
            Click(Buttons(view).Single(b=>b.Content is CommandGlyph { IconName:"cloud" }));
            Assert.True(vm.All); Assert.DoesNotContain(Buttons(view),b=>b.IsVisible && b.Command==vm.SortColumn);
            var row=Assert.Single(vm.Rows); Assert.Equal("dropbox",row.Icon); Assert.Equal("Dropbox",row.MiddleColumn); Assert.Equal("0 B / 100 B",row.LastColumn);
        }); } finally { vm.SetVisible(false); }
    });

    [Fact] public void Opening_provider_menu_does_not_connect_until_Dropbox_is_chosen() => wpf.Run(_ => {
        var host=Host(); var vm=new ConnectionsViewModel(host,new RecordingExternalActions());
        WithView(new ConnectionsView {DataContext=vm},view=>{
            var add=Buttons(view).OfType<OverflowMenuButton>().Single(b=>Equals(b.ToolTip,"Add account"));
            var before=host.Sends;
            typeof(OverflowMenuButton).GetMethod("OnClick",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(add,null);
            try { var menu=add.ContextMenu; menu.UpdateLayout(); Assert.True(menu.IsOpen); Assert.Equal(before,host.Sends);
                var provider=Assert.IsType<WorkspaceMenuItem>(Assert.Single(menu.Items)); Assert.Equal("Dropbox",provider.Header);
                Assert.Equal("dropbox",Assert.IsType<CommandGlyph>(provider.Icon).IconName); Assert.Same(vm.Connect,provider.Command);
                provider.Command.Execute(null); Assert.Equal(2,vm.Rows.Count);
            } finally {add.ContextMenu.IsOpen=false;}
        });
    });

    [Fact] public void Account_quota_keeps_zero_and_missing_values_distinct() {
        var facts=new AccountInfo("account","Account A",0,100,Provider:"dropbox");
        var row=new ConnectionsViewModel.AccountRow(facts.Id,facts,0);
        Assert.Equal("0 B / 100 B",row.Space); Assert.Equal("Unavailable / 100 B",(row with {Facts=facts with {UsedBytes=null}}).Space);
        Assert.Equal("Unavailable",(row with {Facts=null}).Space);
    }
}
