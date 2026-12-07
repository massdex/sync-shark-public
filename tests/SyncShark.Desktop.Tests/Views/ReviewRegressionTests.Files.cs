using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.Tests.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using Massdex.SyncShark.Desktop.ViewModels.Files;
using Massdex.SyncShark.Desktop.Views.Files;

namespace Massdex.SyncShark.Desktop.Tests.Views;

public sealed partial class ReviewRegressionTests
{
    [Fact] public void Live_delta_keeps_scroll_offset_and_selection_and_grid_keys_extend_the_click_anchor()=>wpf.Run(_=>{
        var source=new FilesReadTests.Source {Children=Enumerable.Range(0,200).Select(i=>new FolderChild(i.ToString("D3"),false)).ToArray()};
        var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{});
        vm.Scope("account");var view=new FilesView{DataContext=vm};WithView(view,_=>{
            var list=(FilesList)view.FindName("List");var first=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            var viewer=((VirtualizingStackPanel)System.Windows.Media.VisualTreeHelper.GetParent(first)).ScrollOwner;
            var selected=vm.Rows[65];list.SelectedItem=selected;viewer.ScrollToVerticalOffset(800);view.UpdateLayout();double offset=viewer.VerticalOffset;Assert.True(offset>0);
            source.Reads.Last().Page(FilesReadTests.Source.Frame(new FolderChild(selected.Name,false,Size:1234))).GetAwaiter().GetResult();
            view.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);view.UpdateLayout();Assert.Equal(offset,viewer.VerticalOffset);Assert.Equal(1234L,Assert.Single(vm.Selected).Item.Size);
            vm.ToggleView.Execute(null);view.UpdateLayout();view.TileSelect(vm.Rows[2],ModifierKeys.None);view.TileSelect(vm.Rows[5],ModifierKeys.Shift);
            Assert.Equal(vm.Rows.Skip(2).Take(4),vm.Selected);Assert.True(view.SelectByKey(vm.Rows[5],Key.Left,ModifierKeys.Shift));Assert.Equal(vm.Rows.Skip(2).Take(3),vm.Selected);
            Assert.True(view.SelectByKey(vm.Rows[3],Key.Space,ModifierKeys.Control));Assert.Equal(new[]{vm.Rows[2],vm.Rows[4]},vm.Selected);
            vm.Scope("");vm.Visit(new("account","Parent/Child/Deep"));var crumbs=(WrapPanel)view.FindName("Breadcrumb");crumbs.Width=1;view.UpdateLayout();
            Assert.Contains(crumbs.Children.OfType<Button>(),button=>button.CommandParameter is FilesViewModel.Location("account",""));
            Assert.Contains(crumbs.Children.OfType<Button>(),button=>button.ContextMenu?.Items.Count==2);
        });
    });
}
