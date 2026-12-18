using System.Reflection;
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

    private static string SampleThumbnail(){
        var encoder=new System.Windows.Media.Imaging.JpegBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(1,1,96,96,System.Windows.Media.PixelFormats.Gray8,null,new byte[]{0},1)));
        using var jpeg=new System.IO.MemoryStream();encoder.Save(jpeg);return Convert.ToBase64String(jpeg.ToArray());
    }

    /// <summary>Thumbnail retry and visibility recovery settle only the thumbnail failure.</summary>
    [Theory, InlineData("Light",false), InlineData("Dark",false), InlineData("Light",true), InlineData("Dark",true), InlineData("Light",true,true)]
    public void Thumbnail_failure_is_visible_and_retry_requests_it_again(string theme,bool reopen,bool folderFailure=false)=>wpf.Run(app=>{
        var resources=app.Resources.MergedDictionaries;var prior=resources[0];
        var source=new FilesReadTests.Source {Children=[new("Picture.jpg",false)]};var calls=0;var jpeg=SampleThumbnail();
        source.ThumbnailPage=(p,_)=>++calls==1?throw new System.IO.IOException("Preview unavailable"):Task.FromResult(new Page<Thumbnail>([new(p.Paths.Single(),jpeg)],null));
        var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        try{resources[0]=new ResourceDictionary{Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
            vm.Scope("account");var view=new FilesView{DataContext=vm,Background=(System.Windows.Media.Brush)app.FindResource("Canvas"),Foreground=(System.Windows.Media.Brush)app.FindResource("Ink")};
            WithView(view,_=>{vm.SetVisible(true);view.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);view.UpdateLayout();
                FolderChangesRenderTests.PictureFile(view,"FilesThumbnailFailure",theme);
                bool Shows(string message)=>XamlSmokeTests.FindVisualChildren<TextBlock>(view).Any(t=>t.IsVisible && t.Text.Contains(message));
                Assert.Equal(1,calls);Assert.True(Shows("Preview unavailable"));
                if(reopen){vm.SetVisible(false);if(folderFailure)source.ChangesResult=new(ApiResult.Failed,Reason:"Folder unavailable");vm.SetVisible(true);}
                else Assert.Single(Buttons(view),b=>b.IsVisible && Equals(b.Content,Massdex.SyncShark.Desktop.Text.DesktopText.Get("Retry"))).Command.Execute(null);
                view.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);view.UpdateLayout();
                if(reopen && !folderFailure)FolderChangesRenderTests.PictureFile(view,"FilesThumbnailReopened",theme);
                Assert.Equal(2,calls);Assert.False(Shows("Preview unavailable"));Assert.Equal(folderFailure,Shows("Folder unavailable"));
                Assert.Contains(XamlSmokeTests.FindVisualChildren<Image>(view),i=>i.IsVisible && i.DataContext is FilesRow && i.Source is System.Windows.Media.Imaging.BitmapImage);
                Assert.Single(source.Reads,r=>r.Input is FolderChildren);
            });
        }finally{vm.SetVisible(false);resources[0]=prior;}
    });

    /// <summary>The decoder’s Retry requests the selected clip again and reopens its player.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Video_decoder_retry_requests_the_selected_video_and_reopens_the_player(string theme)=>wpf.Run(app=>{
        var resources=app.Resources.MergedDictionaries;var prior=resources[0];
        const string url="https://127.0.0.1:1/clip.mp4";
        var source=new FilesReadTests.Source {Children=[new("Clip.mp4",false)],Preview=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new PreviewResult("video",url)))};var actions=new RecordingExternalActions();
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        try{resources[0]=new ResourceDictionary{Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
            vm.Scope("account");vm.SetVisible(true);WithView(new FilesView{DataContext=vm,Background=(System.Windows.Media.Brush)app.FindResource("Canvas"),Foreground=(System.Windows.Media.Brush)app.FindResource("Ink")},view=>{
                ((ListBox)view.FindName("List")).SelectedIndex=0;
                var player=(MediaElement)view.FindName("Player");
                vm.RowActions.Single(a=>a.Label==Massdex.SyncShark.Desktop.Text.DesktopText.Get("FilesPreview")).Command.Execute(null);
                Assert.Equal(url,player.Source?.AbsoluteUri);
                // WPF constructs these args internally; native decoder failure has no guaranteed delivery time.
                var error=new InvalidOperationException("Cannot decode clip");
                player.RaiseEvent((ExceptionRoutedEventArgs)Activator.CreateInstance(typeof(ExceptionRoutedEventArgs),
                    BindingFlags.Instance | BindingFlags.NonPublic,null,[MediaElement.MediaFailedEvent,player,error],null)!);
                view.UpdateLayout();
                Assert.Null(player.Source);
                Assert.Contains(XamlSmokeTests.FindVisualChildren<TextBlock>(view),t=>t.IsVisible && t.Text==error.Message);
                FolderChangesRenderTests.PictureFile(view,"FilesVideoFailure",theme);
                var retry=Assert.Single(Buttons(view),b=>b.IsVisible && Equals(b.Content,Massdex.SyncShark.Desktop.Text.DesktopText.Get("Retry")));
                retry.Command.Execute(null);
                var clip=new ItemPreview("account","Clip.mp4");Assert.Equal(new[]{clip,clip},source.Reads.Select(r=>r.Input).OfType<ItemPreview>());
                Assert.Single(source.Reads,r=>r.Input is FolderChildren);
                Assert.Equal(url,player.Source?.AbsoluteUri);Assert.True(player.IsVisible);
            });
        }finally{vm.SetVisible(false);resources[0]=prior;}
    });

    [Fact] public void A_thumbnail_that_cannot_be_decoded_leaves_the_others_matched_by_path()=>wpf.Run(_=>{
        var good=SampleThumbnail();
        var source=new FilesReadTests.Source {Children=[new("Bad.jpg",false),new("Good.jpg",false)]};
        // The reply lists the paths in reverse, so a position-matched decode would put each image on the other row.
        source.ThumbnailPage=(p,_)=>Task.FromResult(new Page<Thumbnail>(Enumerable.Reverse(p.Paths).Select(path=>new Thumbnail(path,path.EndsWith("Good.jpg",StringComparison.Ordinal)?good:"AQ==")).ToArray(),null));
        var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");var view=new FilesView{DataContext=vm};WithView(view,_=>{
            vm.SetVisible(true);view.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            static IEnumerable<Image> Images(DependencyObject root){for(var i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);i++){var child=System.Windows.Media.VisualTreeHelper.GetChild(root,i);if(child is Image image)yield return image;foreach(var nested in Images(child))yield return nested;}}
            // Decoded thumbnails are BitmapImages; a row's shell file icon is a separate image, so it is not counted.
            var shown=Images(view).Where(i=>i.DataContext is FilesRow && i.Source is System.Windows.Media.Imaging.BitmapImage).Select(i=>((FilesRow)i.DataContext).Name).ToArray();
            Assert.Equal(["Good.jpg"],shown.Distinct());
        });vm.SetVisible(false);
    });

    [Fact] public void Row_actions_use_the_workspace_menu_and_label_the_online_icon()=>wpf.Run(_=>{
        var source=new FilesReadTests.Source {Children=[new("Note.txt",false)]};var actions=new RecordingExternalActions();
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");vm.SetVisible(true);var view=new FilesView{DataContext=vm};WithView(view,_=>{
            var more=Assert.Single(Buttons(view).OfType<Presentation.OverflowMenuButton>());
            var peer=new System.Windows.Automation.Peers.ButtonAutomationPeer(more);
            ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
            view.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            var menu=more.ContextMenu;menu.UpdateLayout();Assert.True(menu.IsOpen);Assert.Same(view.FindResource("WorkspaceMenu"),menu.Style);
            var item=Assert.Single(menu.Items.OfType<Presentation.WorkspaceMenuItem>(),entry=>entry.Command==vm.OpenOnline);Assert.Equal("external",Assert.IsType<Presentation.CommandGlyph>(item.Icon).IconName);
            Assert.Same(vm.OpenOnline,item.Command);Assert.Equal("Note.txt",Assert.Single(vm.Selected).Name);menu.IsOpen=false;
        });vm.SetVisible(false);
    });

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetKeyboardState([System.Runtime.InteropServices.Out] byte[] state);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetKeyboardState(byte[] state);

    // Change only the harness thread's key state; never send input to the user's foreground window.
    private static void TileInput(FilesView view,FilesRow row,Key key=Key.None,Key modifier=Key.None){
        var bands=(ListBox)view.FindName("Bands");bands.ScrollIntoView(bands.Items.Cast<FilesRow[]>().Single(b=>b.Contains(row)));view.UpdateLayout();
        var tile=Assert.Single(XamlSmokeTests.FindVisualChildren<ListBoxItem>(view),item=>item.IsVisible && item.DataContext==row);
        var saved=new byte[256];Assert.True(GetKeyboardState(saved));var state=new byte[saved.Length];
        if(modifier!=Key.None)state[KeyInterop.VirtualKeyFromKey(modifier)]=0x80;
        try{Assert.True(SetKeyboardState(state));
            if(key==Key.None)tile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=UIElement.PreviewMouseLeftButtonDownEvent});
            else tile.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(tile),Environment.TickCount,key){RoutedEvent=Keyboard.KeyDownEvent});
        }finally{Assert.True(SetKeyboardState(saved));}
    }

    [Fact] public void Grid_range_anchor_follows_its_file_through_a_case_only_rename()=>wpf.Run(_=>{
        var source=new FilesReadTests.Source {Children=[new("a",false),new("b",false),new("c",false),new("d",false)]};
        var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");vm.SetVisible(true);var view=new FilesView{DataContext=vm};WithView(view,_=>{
            vm.ToggleView.Execute(null);view.UpdateLayout();TileInput(view,vm.Rows[1]);
            source.Reads.Last().Page(FilesReadTests.Source.Frame(new FolderChild("B",false))).GetAwaiter().GetResult();view.UpdateLayout();
            TileInput(view,vm.Rows[3],modifier:Key.LeftShift);
            Assert.Equal(new[]{"B","c","d"},vm.Selected.Select(r=>r.Name));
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
            vm.ToggleView.Execute(null);view.UpdateLayout();TileInput(view,vm.Rows[2]);TileInput(view,vm.Rows[5],modifier:Key.LeftShift);
            Assert.Equal(vm.Rows.Skip(2).Take(4),vm.Selected);TileInput(view,vm.Rows[5],Key.Left,Key.LeftShift);Assert.Equal(vm.Rows.Skip(2).Take(3),vm.Selected);
            TileInput(view,vm.Rows[3],Key.Space,Key.LeftCtrl);Assert.Equal(new[]{vm.Rows[2],vm.Rows[4]},vm.Selected);
            vm.Descending=true;view.UpdateLayout();int at=vm.Rows.Select(r=>r.Name).ToList().IndexOf("003");TileInput(view,vm.Rows[at-2],modifier:Key.LeftShift);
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
