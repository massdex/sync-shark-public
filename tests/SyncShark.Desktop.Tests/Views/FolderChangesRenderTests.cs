using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Notices;
using static Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderChangeRow;

namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed class FolderChangesRenderTests(WpfTestApp wpf)
{
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task Folder_surfaces_render_in_both_themes(string theme) {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account");
        var host=new ReleasedCommandHost([pair]); var external=new RecordingExternalActions(); var dialogs=new RecordingDialogService();
        await host.Call("pair.setExclusion",new SetExclusion("p",[new("Photos","both",null,null)],false));
        var vm=new PairsViewModel(host,dialogs,external,new(host,external)); await vm.LoadExclusions();
        var form=new FolderSave(host,"p",[new("Photos",Both,Synced),new("Archive",Synced,Dropbox)]); await form.Preview(); Assert.True(form.Ready);
        var notice=new ItemInfo("Photos",Text:"Photos is on this PC while the folder is set to Only in Dropbox. Sync Shark is not syncing it.",Code:nameof(global::SyncShark.Core.Contracts.TextKey.InfoAppearedOnPc),Actions:["retry","ignore"]);
        host.Items("p").Add((notice,false)); var notices=new NoticesViewModel(host,dialogs); notices.Refresh(); await notices.Load; notices.Row=notice;
        const string reason="Windows cannot use this name. Rename it in Dropbox to sync it.";
        foreach (var path in new[] { "Photos/Spring/example?.txt", "Photos/Winter/report?.txt" })
            host.Items("p").Add((new(path, Text:reason, Actions:["retry","ignore"]),false));
        notices.Refresh(); await notices.Load;
        notices.Choices.Reasons.Single(c=>c.Label.StartsWith(reason,StringComparison.Ordinal)).Selected=true; await notices.Load;
        wpf.Run(app=>{
            var resources=app.Resources.MergedDictionaries; var before=resources[0];
            resources[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
            try {
                var pairs=new PairsView {DataContext=vm}; Layout(pairs,860,620); var tabs=Tree(pairs).OfType<TabControl>().First(tab=>tab.ActualWidth>0); tabs.SelectedIndex=2; pairs.UpdateLayout();
                Picture(pairs,"Exclusions","Photos");
                var window=new FolderSaveWindow {DataContext=form}; var content=(FrameworkElement)window.Content; window.Content=null; content.DataContext=form;
                Layout(content,540,560); Picture(content,"Save","Confirm folder changes");
                Assert.True(form.Rows[0].ShowChoices); XamlSmokeTests.FirstSyncRendered(content,content.FindResource("StackedSettingRow")); // the Synced row offers both first-sync choices
                form.Rows[0].Outcome=Pc; content.UpdateLayout(); Picture(content,"Save-PC-only","Remove from Dropbox"); window.Close();
                var editor=new PairEditor {DataContext=vm}; Layout(editor,760,540); Picture(editor,"Edit-pair","Dropbox"); Assert.Equal(vm.AccountEditable,AccountBox().IsEnabled);
                Assert.Equal(nameof(vm.Editable),System.Windows.Data.BindingOperations.GetBinding(Tree(editor).OfType<TabControl>().First(),UIElement.IsEnabledProperty)?.Path.Path); // a save in flight freezes every editor input
                vm.Add.ExecuteAsync().GetAwaiter().GetResult(); editor.UpdateLayout(); Picture(editor,"Add-pair","Dropbox"); Assert.True(AccountBox().IsEnabled); Assert.Equal(vm.Account,AccountBox().SelectedValue);
                Assert.Equal(4,Tree(editor).OfType<TabItem>().Count(tab=>tab.Visibility==Visibility.Visible)); Assert.Equal(2,Tree(editor).OfType<TreeView>().Count());
                Assert.DoesNotContain(Tree(editor).OfType<TextBox>(),box=>box.Text==vm.NameDraft); Assert.DoesNotContain(Tree(editor).OfType<TextBlock>(),text=>text.Visibility==Visibility.Visible && text.Text.Contains(vm.NameDraft));
                ComboBox AccountBox()=>Tree(editor).OfType<ComboBox>().Single(box=>System.Windows.Automation.AutomationProperties.GetName(box)=="Account");
                var view=new NoticesView {DataContext=notices}; Layout(view,860,440); Picture(view,"Notice","Photos");
                Layout(view,860,520); Picture(view,"FilteredNotices","example?.txt");
            } finally { resources[0]=before; }
            void Layout(FrameworkElement view,int width,int height) {
                if(view is Control control) {control.Background=(Brush)app.FindResource("Canvas"); control.Foreground=(Brush)app.FindResource("Ink");}
                view.Width=width; view.Height=height; view.Measure(new(width,height)); view.Arrange(new(0,0,width,height)); view.UpdateLayout();
            }
            void Picture(FrameworkElement view,string name,string expected) {
                Assert.Contains(Tree(view).OfType<TextBlock>(),text=>text.Visibility==Visibility.Visible && text.Text.Contains(expected));
                if(Environment.GetEnvironmentVariable("SYNC_SHARK_FOLDER_SCREENSHOTS") is not {} destination) return;
                var bitmap=new RenderTargetBitmap((int)view.Width,(int)view.Height,96,96,PixelFormats.Pbgra32); bitmap.Render(view);
                var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap)); using var stream=File.Create(Path.Combine(destination,$"{name}-{theme}.png")); png.Save(stream);
            }
        });
    }
    private static IEnumerable<DependencyObject> Tree(DependencyObject parent) {
        yield return parent;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++) foreach(var node in Tree(VisualTreeHelper.GetChild(parent,i))) yield return node;
    }
}
