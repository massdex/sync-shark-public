using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.Tests.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using Massdex.SyncShark.Desktop.ViewModels.Files;
using Massdex.SyncShark.Desktop.Views.Files;
using Massdex.SyncShark.Desktop.Views.Shell;
using Massdex.SyncShark.Desktop.ViewModels;

namespace Massdex.SyncShark.Desktop.Tests.Views;

public sealed partial class ReviewRegressionTests
{
    [Fact] public void Files_is_active_only_on_the_selected_page_of_a_shown_window()=>wpf.Run(_=>{
        var host=TestHost.CreateHost();
        using var shell=new ShellViewModel(host,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),host.Commands);
        shell.LoadAsync().GetAwaiter().GetResult();
        var home=shell.SelectedNavigation;var entry=shell.Navigation.Single(n=>n.ViewModel is FilesViewModel);var files=(FilesViewModel)entry.ViewModel;
        var window=new MainWindow {DataContext=shell,ShowActivated=false,ShowInTaskbar=false};
        try {
            shell.SelectedNavigation=entry;Assert.False(files.Visible);
            window.Show();Assert.True(files.Visible);
            window.WindowState=WindowState.Minimized;Assert.False(files.Visible);
            window.WindowState=WindowState.Normal;Assert.True(files.Visible);
            shell.SelectedNavigation=home;Assert.False(files.Visible);
            shell.SelectedNavigation=entry;Assert.True(files.Visible);
            window.Hide();Assert.False(files.Visible);
        } finally {window.Hide();window.DataContext=null;window.Close();}
    });

    [Fact] public void Hiding_cancels_realized_thumbnails_and_showing_requeues_them()=>wpf.Run(_=>{
        var source=new FilesReadTests.Source {Children=[new("Picture.jpg",false)]};
        var requests=new List<CancellationToken>();
        source.ThumbnailPage=(_,ct)=>{requests.Add(ct);return new TaskCompletionSource<Page<Thumbnail>>().Task.WaitAsync(ct);};
        var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");var view=new FilesView{DataContext=vm};WithView(view,_=>{
            void Drain()=>view.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            Drain();Assert.Empty(requests);
            vm.SetVisible(true);Drain();var first=Assert.Single(requests);Assert.False(first.IsCancellationRequested);
            vm.SetVisible(false);Drain();Assert.True(first.IsCancellationRequested);Assert.Single(requests);
            vm.SetVisible(true);Drain();Assert.Equal(2,requests.Count);Assert.False(requests[1].IsCancellationRequested);
            vm.SetVisible(false);Drain();Assert.True(requests[1].IsCancellationRequested);
        });
    });

    [Fact] public void Row_actions_use_the_workspace_menu_and_label_the_online_icon()=>wpf.Run(_=>{
        var source=new FilesReadTests.Source {Children=[new("Note.txt",false)]};var actions=new RecordingExternalActions();
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");vm.SetVisible(true);var view=new FilesView{DataContext=vm};WithView(view,_=>{
            var more=Assert.Single(Buttons(view).OfType<Presentation.OverflowMenuButton>());
            typeof(Presentation.OverflowMenuButton).GetMethod("OnClick",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(more,null);
            var menu=more.ContextMenu;menu.UpdateLayout();Assert.True(menu.IsOpen);Assert.Same(view.FindResource("WorkspaceMenu"),menu.Style);
            var item=Assert.IsType<Presentation.WorkspaceMenuItem>(Assert.Single(menu.Items));Assert.Equal("external",Assert.IsType<Presentation.CommandGlyph>(item.Icon).IconName);
            Assert.Same(vm.OpenOnline,item.Command);Assert.Equal("Note.txt",Assert.Single(vm.Selected).Name);menu.IsOpen=false;
        });vm.SetVisible(false);
    });

    [Fact] public void Live_delta_keeps_scroll_offset_and_selection_and_grid_keys_extend_the_click_anchor()=>wpf.Run(_=>{
        var source=new FilesReadTests.Source {Children=Enumerable.Range(0,200).Select(i=>new FolderChild(i.ToString("D3"),false)).ToArray()};
        var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");vm.SetVisible(true);var view=new FilesView{DataContext=vm};WithView(view,_=>{
            var list=(FilesList)view.FindName("List");var first=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            var viewer=((VirtualizingStackPanel)System.Windows.Media.VisualTreeHelper.GetParent(first)).ScrollOwner;
            var selected=vm.Rows[65];list.SelectedItem=selected;viewer.ScrollToVerticalOffset(800);view.UpdateLayout();double offset=viewer.VerticalOffset;Assert.True(offset>0);
            source.Reads.Last().Page(FilesReadTests.Source.Frame(new FolderChild(selected.Name,false,Size:1234))).GetAwaiter().GetResult();
            view.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);view.UpdateLayout();Assert.Equal(offset,viewer.VerticalOffset);Assert.Equal(1234L,Assert.Single(vm.Selected).Item.Size);
            vm.ToggleView.Execute(null);view.UpdateLayout();view.TileSelect(vm.Rows[2],ModifierKeys.None);view.TileSelect(vm.Rows[5],ModifierKeys.Shift);
            Assert.Equal(vm.Rows.Skip(2).Take(4),vm.Selected);Assert.True(view.SelectByKey(vm.Rows[5],Key.Left,ModifierKeys.Shift));Assert.Equal(vm.Rows.Skip(2).Take(3),vm.Selected);
            Assert.True(view.SelectByKey(vm.Rows[3],Key.Space,ModifierKeys.Control));Assert.Equal(new[]{vm.Rows[2],vm.Rows[4]},vm.Selected);
            vm.Descending=true;view.UpdateLayout();int at=vm.Rows.Select(r=>r.Name).ToList().IndexOf("003");view.TileSelect(vm.Rows[at-2],ModifierKeys.Shift);
            Assert.Equal(vm.Rows.Skip(at-2).Take(3),vm.Selected); // the anchor follows its row through the re-sort
            vm.Scope("");vm.Visit(new("account","Parent/Child/Deep"));var crumbs=(ItemsControl)view.FindName("Breadcrumb");crumbs.Width=1;view.UpdateLayout();
            Assert.Contains(Buttons(crumbs),button=>button.CommandParameter is FilesViewModel.Location("account",""));
            var overflow=Assert.Single(Buttons(crumbs),button=>button.ContextMenu!=null);
            Assert.Same(view.FindResource("WorkspaceMenu"),overflow.ContextMenu.Style);
            var ancestors=overflow.ContextMenu.Items.Cast<MenuItem>().ToArray();
            Assert.Equal(new[]{"Parent","Child"},ancestors.Select(item=>item.Header));
            Assert.All(ancestors,item=>Assert.NotNull(item.Icon));
            ancestors[1].Command.Execute(ancestors[1].CommandParameter);Assert.Equal("Parent/Child",vm.Current.Path);
        });
        vm.SetVisible(false);
    });
}
