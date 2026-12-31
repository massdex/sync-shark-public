using System.Reflection;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Tests.Presentation;
using Massdex.SyncShark.Desktop.Tests.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.Files;
using Massdex.SyncShark.Desktop.Views.Files;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The Files page: its rows, its previews and its selection.</summary>
[Collection(nameof(WpfCollection))]
public sealed class FilesPageTests(WpfTestApp wpf)
{
    /// <summary>A hidden window or another page stops the work of Files.</summary>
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

    /// <summary>Pictures are asked for only while the page shows.</summary>
    [Fact] public void Hiding_cancels_realized_thumbnails_and_showing_requeues_them()=>wpf.Run(_=>{
        var source=new FilesReadTests.Source {Children=[new("Picture.jpg",false,Thumbnail:true)]};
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

    /// <summary>Thumbnail retry and visibility recovery settle only the thumbnail failure, and the Retry leaves one line in the log and no other.</summary>
    [Theory, InlineData("Light",false), InlineData("Dark",false), InlineData("Light",true), InlineData("Dark",true), InlineData("Light",true,true)]
    public void Thumbnail_failure_is_visible_and_retry_requests_it_again(string theme,bool reopen,bool folderFailure=false)=>wpf.Run(theme,app=>{
        var source=new FilesReadTests.Source {Children=[new("Picture.jpg",false,Thumbnail:true)]};var calls=0;var jpeg=SampleThumbnail();
        source.ThumbnailPage=(p,_)=>++calls==1?throw new System.IO.IOException("Preview unavailable"):Task.FromResult(new Page<Thumbnail>([new(p.Paths.Single(),jpeg)],null));
        var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        try{
            vm.Scope("account");var view=new FilesView{DataContext=vm,Background=(System.Windows.Media.Brush)app.FindResource("Canvas"),Foreground=(System.Windows.Media.Brush)app.FindResource("Ink")};
            WithView(view,_=>{vm.SetVisible(true);view.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);view.UpdateLayout();
                FolderChangesRenderTests.PictureFile(view,"FilesThumbnailFailure",theme);
                bool Shows(string message)=>FindVisualChildren<TextBlock>(view).Any(t=>t.IsVisible && t.Text.Contains(message));
                Assert.Equal(1,calls);Assert.True(Shows("Preview unavailable"));
                if(reopen){vm.SetVisible(false);if(folderFailure)source.ChangesResult=new(ApiResult.Failed,Reason:"Folder unavailable");vm.SetVisible(true);}
                else {
                    var retry=Assert.Single(Buttons(view),b=>b.IsVisible && Equals(b.Content,ClientText.Get(ClientKey.Retry)));
                    FailureLog.Presses(()=>retry.Command.Execute(null),nameof(ClientKey.Retry)).GetAwaiter().GetResult();
                }
                view.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);view.UpdateLayout();
                if(reopen && !folderFailure)FolderChangesRenderTests.PictureFile(view,"FilesThumbnailReopened",theme);
                Assert.Equal(2,calls);Assert.False(Shows("Preview unavailable"));Assert.Equal(folderFailure,Shows("Folder unavailable"));
                Assert.Contains(FindVisualChildren<Image>(view),i=>i.IsVisible && i.DataContext is FilesRow && i.Source is System.Windows.Media.Imaging.BitmapImage);
                Assert.Single(source.Reads,r=>r.Input is FolderChildren);
            });
        }finally{vm.SetVisible(false);}
    });

    /// <summary>One refused answer is told once: scrolling asks for no further picture until Retry, which brings them all.</summary>
    [Fact] public void Scrolling_after_a_refused_picture_answer_asks_again_only_with_Retry()=>wpf.Run(_=>{
        var source=new FilesReadTests.Source {Children=[..Enumerable.Range(0,200).Select(n=>new FolderChild($"Picture {n:000}.jpg",false,Thumbnail:true))]};var asked=new List<string[]>();var jpeg=SampleThumbnail();
        source.ThumbnailPage=(p,_)=>{asked.Add([..p.Paths]);return asked.Count==1?throw new System.IO.IOException("Preview unavailable"):Task.FromResult(new Page<Thumbnail>([..p.Paths.Select(path=>new Thumbnail(path,jpeg))],null));};
        var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");var view=new FilesView{DataContext=vm};
        try{WithView(view,_=>{
            void Drain(){view.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);view.UpdateLayout();}
            var list=(ListBox)view.FindName("List");var failure=(ContentControl)view.FindName("ThumbnailFailure");
            vm.SetVisible(true);Drain();Assert.Single(asked);
            list.ScrollIntoView(list.Items[^1]);Drain();Assert.Single(asked);Assert.NotNull(failure.Content);
            ((System.Windows.Input.ICommand)failure.Tag).Execute(null);Drain();
            Assert.Null(failure.Content);Assert.Contains(asked.Skip(1),paths=>paths.Contains("Picture 199.jpg"));
            var count=asked.Count;list.ScrollIntoView(list.Items[100]);Drain();Assert.True(asked.Count>count);
        });}finally{vm.SetVisible(false);}
    });

    /// <summary>A picture load that .NET refuses, and its failing Retry, show our words and leave the cause in the log.</summary>
    [Fact] public void A_failed_picture_load_and_retry_show_our_words_and_log_the_cause()=>wpf.Run(_=>{
        var source=new FilesReadTests.Source {Children=[new("Picture.jpg",false,Thumbnail:true)],ThumbnailPage=(_,_)=>{FailureLog.Fail();return null!;}};
        var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");var view=new FilesView{DataContext=vm};
        static void Fails(Action action)=>Assert.Contains(FailureLog.Raw,Assert.Single(FailureLog.Of(action)).Text);
        try{WithView(view,_=>{
            var failure=(ContentControl)view.FindName("ThumbnailFailure");
            Fails(()=>{vm.SetVisible(true);view.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);});
            Assert.Equal(FailureLog.Shown,failure.Content);
            Fails(()=>((System.Windows.Input.ICommand)failure.Tag).Execute(null));
            Assert.Equal(FailureLog.Shown,failure.Content);
        });}finally{vm.SetVisible(false);}
    });

    /// <summary>The decoder’s Retry requests the selected clip again and reopens its player.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Video_decoder_retry_requests_the_selected_video_and_reopens_the_player(string theme)=>wpf.Run(theme,app=>{
        const string url="https://127.0.0.1:1/clip.mp4";
        var source=new FilesReadTests.Source {Children=[new("Clip.mp4",false,Preview:true)],Preview=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new PreviewResult("video",url)))};var actions=new RecordingExternalActions();
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        try{
            vm.Scope("account");vm.SetVisible(true);WithView(new FilesView{DataContext=vm,Background=(System.Windows.Media.Brush)app.FindResource("Canvas"),Foreground=(System.Windows.Media.Brush)app.FindResource("Ink")},view=>{
                ((ListBox)view.FindName("List")).SelectedIndex=0;
                var player=(MediaElement)view.FindName("Player");
                vm.RowActions.Single(a=>a.Label==ClientText.Get(ClientKey.FilesPreview)).Command.Execute(null);
                Assert.Equal(url,player.Source?.AbsoluteUri);
                // WPF constructs these args internally; native decoder failure has no guaranteed delivery time.
                var error=new InvalidOperationException("Cannot decode clip");using var log=new FailureLog();
                player.RaiseEvent((ExceptionRoutedEventArgs)Activator.CreateInstance(typeof(ExceptionRoutedEventArgs),
                    BindingFlags.Instance | BindingFlags.NonPublic,null,[MediaElement.MediaFailedEvent,player,error],null)!);
                view.UpdateLayout();
                Assert.Null(player.Source);
                Assert.Contains(FindVisualChildren<TextBlock>(view),t=>t.IsVisible && t.Text==FailureLog.Shown);Assert.Contains(error.Message,Assert.Single(log.Lines()));
                FolderChangesRenderTests.PictureFile(view,"FilesVideoFailure",theme);
                var retry=Assert.Single(Buttons(view),b=>b.IsVisible && Equals(b.Content,ClientText.Get(ClientKey.Retry)));
                retry.Command.Execute(null);
                var clip=new ItemPreview("account","Clip.mp4");Assert.Equal(new[]{clip,clip},source.Reads.Select(r=>r.Input).OfType<ItemPreview>());
                Assert.Single(source.Reads,r=>r.Input is FolderChildren);
                Assert.Equal(url,player.Source?.AbsoluteUri);Assert.True(player.IsVisible);
            });
        }finally{vm.SetVisible(false);}
    });

    /// <summary>One damaged picture does not shift or stop the others.</summary>
    [Fact] public void A_thumbnail_that_cannot_be_decoded_leaves_the_others_matched_by_path()=>wpf.Run(_=>{
        var good=SampleThumbnail();
        var source=new FilesReadTests.Source {Children=[new("Bad.jpg",false,Thumbnail:true),new("Good.jpg",false,Thumbnail:true),new("Unmarked.jpg",false)]};
        // The reply lists the paths in reverse, so a position-matched decode would put each image on the other row.
        source.ThumbnailPage=(p,_)=>Task.FromResult(new Page<Thumbnail>(Enumerable.Reverse(p.Paths).Select(path=>new Thumbnail(path,path.EndsWith("Good.jpg",StringComparison.Ordinal)?good:"AQ==")).ToArray(),null));
        var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");var view=new FilesView{DataContext=vm};WithView(view,_=>{
            vm.SetVisible(true);view.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            // Decoded thumbnails are BitmapImages; a row's shell file icon is a separate image, so it is not counted.
            var shown=FindVisualChildren<Image>(view).Where(i=>i.DataContext is FilesRow && i.Source is System.Windows.Media.Imaging.BitmapImage).Select(i=>((FilesRow)i.DataContext).Name).ToArray();
            Assert.Equal(["Good.jpg"],shown.Distinct());
            // Only what the host marked is asked for, whatever its name says.
            Assert.Equal(["Bad.jpg","Good.jpg"],source.Reads.Select(r=>r.Input).OfType<ItemThumbnails>().SelectMany(p=>p.Paths).Distinct().Order());
        });vm.SetVisible(false);
    });

    /// <summary>A row uses the app's own menu, and its online sign has a name.</summary>
    [Fact] public void Row_actions_use_the_workspace_menu_and_label_the_online_icon()=>wpf.Run(_=>{
        var source=new FilesReadTests.Source {Children=[new("Note.txt",false)]};var actions=new RecordingExternalActions();
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");vm.SetVisible(true);var view=new FilesView{DataContext=vm};WithView(view,_=>{
            var more=Assert.Single(Buttons(view).OfType<Massdex.SyncShark.Desktop.Presentation.OverflowMenuButton>());
            var peer=new System.Windows.Automation.Peers.ButtonAutomationPeer(more);
            ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
            view.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            var menu=more.ContextMenu;menu.UpdateLayout();Assert.True(menu.IsOpen);Assert.Same(view.FindResource("WorkspaceMenu"),menu.Style);
            var item=Assert.Single(menu.Items.OfType<Massdex.SyncShark.Desktop.Presentation.WorkspaceMenuItem>(),entry=>entry.Command==vm.OpenOnline);Assert.Equal("external",Assert.IsType<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(item.Icon).IconName);
            Assert.Same(vm.OpenOnline,item.Command);Assert.Equal("Note.txt",Assert.Single(vm.Selected).Name);menu.IsOpen=false;
        });vm.SetVisible(false);
    });

    /// <summary>A double-clicked file that Windows cannot launch leaves one failure line, an open page and no Retry, which would read the folder; among several selected rows it is the clicked one that opens.</summary>
    [Theory, InlineData("Light",false), InlineData("Dark",true)]
    public void A_double_clicked_file_that_cannot_be_launched_is_reported_once(string theme,bool several)=>wpf.Run(theme,app=>{
        var source=new FilesReadTests.Source {Children=[new("a.txt",false),new("b.txt",false)]};var actions=new RecordingExternalActions {Launch=FailureLog.Fail};
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");vm.SetVisible(true);var view=new FilesView{DataContext=vm,Background=(System.Windows.Media.Brush)app.FindResource("Canvas"),Foreground=(System.Windows.Media.Brush)app.FindResource("Ink")};WithView(view,_=>{
            var list=(FilesList)view.FindName("List");if(several)list.SelectAll();else list.SelectedItem=vm.Rows[1];
            Assert.Equal(several?2:1,vm.Selected.Count);
            var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
            // The source is the clicked row, as WPF reports it.
            var failure=Assert.Single(FailureLog.Of(()=>list.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=Control.MouseDoubleClickEvent,Source=row})));
            Assert.Equal((nameof(FilesViewModel),nameof(FormatException)+": "+FailureLog.Raw),failure);
            Assert.EndsWith("?preview=b.txt",Assert.Single(actions.OpenedLinks));Assert.Equal(FailureLog.Shown,vm.ErrorMessage);
            void Shows(bool text,bool retry){view.UpdateLayout();
                Assert.Equal(text,FindVisualChildren<TextBlock>(view).Any(t=>t.IsVisible && t.Text==vm.ErrorMessage));
                Assert.Equal(retry,Buttons(view).Any(b=>b.IsVisible && Equals(b.Content,ClientText.Get(ClientKey.Retry))));}
            Shows(true,false);FolderChangesRenderTests.PictureFile(view,"FilesLaunchFailure",theme);
            actions.Launch=()=>{};vm.OpenOnline.Execute(vm.Rows[1]);Assert.Equal(2,actions.OpenedLinks.Count);Assert.False(vm.HasError);
            Assert.Single(source.Reads,r=>r.Input is FolderChildren);
            // A folder that could not be read is what Retry is for; opening a file does not take that away.
            vm.SetVisible(false);source.ChangesResult=new(ApiResult.Failed,Reason:"fixture");vm.SetVisible(true);Shows(true,true);FolderChangesRenderTests.PictureFile(view,"FilesFolderFailure",theme);
            vm.OpenOnline.Execute(vm.Rows[1]);Shows(true,true);
            vm.SetVisible(false);vm.SetVisible(true);Assert.False(vm.HasError);
        });vm.SetVisible(false);
    });

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetKeyboardState([System.Runtime.InteropServices.Out] byte[] state);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetKeyboardState(byte[] state);

    // Change only the harness thread's key state; never send input to the user's foreground window.
    private static void TileInput(FilesView view,FilesRow row,Key key=Key.None,Key modifier=Key.None){
        var bands=(ListBox)view.FindName("Bands");bands.ScrollIntoView(bands.Items.Cast<FilesRow[]>().Single(b=>b.Contains(row)));view.UpdateLayout();
        var tile=Assert.Single(FindVisualChildren<ListBoxItem>(view),item=>item.IsVisible && item.DataContext==row);
        var saved=new byte[256];Assert.True(GetKeyboardState(saved));var state=new byte[saved.Length];
        if(modifier!=Key.None)state[KeyInterop.VirtualKeyFromKey(modifier)]=0x80;
        try{Assert.True(SetKeyboardState(state));
            if(key==Key.None)tile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=UIElement.PreviewMouseLeftButtonDownEvent});
            else tile.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(tile),Environment.TickCount,key){RoutedEvent=Keyboard.KeyDownEvent});
        }finally{Assert.True(SetKeyboardState(saved));}
    }

    /// <summary>A range selection still starts at its file after only the capitals changed.</summary>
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

    /// <summary>A change in the folder moves neither the view nor the selection.</summary>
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
            Assert.Contains(Buttons(crumbs),button=>button.CommandParameter is Location("account",""));
            var overflow=Assert.Single(Buttons(crumbs),button=>button.ContextMenu!=null);
            Assert.Same(view.FindResource("WorkspaceMenu"),overflow.ContextMenu.Style);
            var ancestors=overflow.ContextMenu.Items.Cast<MenuItem>().ToArray();
            Assert.Equal(new[]{"Parent","Child"},ancestors.Select(item=>item.Header));
            Assert.All(ancestors,item=>Assert.NotNull(item.Icon));
            ancestors[1].Command.Execute(ancestors[1].CommandParameter);Assert.Equal("Parent/Child",vm.Current.Path);
        });
        vm.SetVisible(false);
    });

    /// <summary>The menu of a file, a folder and a deleted item opens with all its entries and their signs, from the button and from the menu key.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Every_kind_of_row_opens_its_menu_with_a_sign_on_each_entry(string theme) => wpf.Run(theme, app =>
    {
        var source = new FilesReadTests.Source
        {
            Children = [new("Photos", true, Id: "id:1"), new("Notes.txt", false, Id: "id:2", Rev: "1", Preview: true), new("Old plan.txt", false, Id: "id:3", Deleted: true)],
        };
        var actions = new RecordingExternalActions();
        var vm = new FilesViewModel(source, new ConnectionsViewModel(source, actions), actions, () => { }, () => { });
        vm.Scope("account");
        vm.ShowDeleted = true;
        vm.SetVisible(true);
        var view = new FilesView { DataContext = vm, Background = (Brush)app.FindResource("Canvas"), Foreground = (Brush)app.FindResource("Ink") };
        WithView(view, _ =>
        {
            FolderChangesRenderTests.PictureFile(view, "Files", theme);
            Assert.Equal(3, vm.Rows.Count);
            foreach (var row in vm.Rows)
            {
                var more = Buttons(view).OfType<OverflowMenuButton>().Single(button => button.DataContext == row);
                // The click runs here first, so what it throws reaches this test and not the dispatcher.
                more.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                OverflowMenuButtonTests.Invoke(more);
                CheckMenu(more.ContextMenu, row.Item.Deleted == true ? "Deleted" : row.Kind);
                var list = (ListBox)view.FindName("List");
                list.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(list), Environment.TickCount, Key.Apps) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                CheckMenu(Assert.Single(OpenMenus()), null);
            }
        });
        vm.SetVisible(false);

        void CheckMenu(ContextMenu menu, string? picture)
        {
            Assert.True(menu.IsOpen);
            menu.UpdateLayout();
            if (picture != null) FolderChangesRenderTests.PictureFile(menu, "FilesMenu-" + picture, theme);
            var entries = menu.Items.Cast<WorkspaceMenuItem>().ToArray();
            Assert.NotEmpty(entries);
            Assert.Equal(vm.RowActions.Select(action => action.Label), entries.Select(entry => entry.Header));
            Assert.All(entries, entry => Assert.NotNull(((CommandGlyph)entry.Icon).Content));
            menu.IsOpen = false;
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }
    });

    /// <summary>Submission closes before the host answers. The answer changes the name, never the open state.</summary>
    [Theory, InlineData(true, true), InlineData(false, false), InlineData(true, false), InlineData(false, true)]
    public void Folder_submission_closes_before_the_answer(bool enter, bool refused) => wpf.Run(_ =>
        WithFolderEditor((view, source, sign, popup, box) =>
        {
            var answer = new TaskCompletionSource<ApiResult>();
            var sent = new List<CreateFolder>();
            source.Create = folder =>
            {
                sent.Add(folder);
                return answer.Task;
            };
            var submit = Assert.Single(Buttons(popup.Child));
            Assert.False(submit.IsEnabled);
            box.Text = "Photos";
            Assert.True(submit.IsEnabled);
            if (enter) Press(box, Key.Enter);
            else OverflowMenuButtonTests.Invoke(submit);
            Assert.Equal(new CreateFolder("account", "Parent", "Photos"), Assert.Single(sent));
            Assert.False(popup.IsOpen);
            Assert.True(sign.IsFocused);
            if (!refused) OverflowMenuButtonTests.Invoke(sign);
            answer.SetResult(refused ? new(ApiResult.Failed, Reason: "Name taken") : new(ApiResult.Ok));
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            view.UpdateLayout();
            Assert.Equal(!refused, popup.IsOpen);
            if (refused)
            {
                Assert.Contains(FindVisualChildren<TextBlock>(view), t => t.IsVisible && t.Text == "Name taken");
                OverflowMenuButtonTests.Invoke(sign);
            }
            Assert.True(box.IsVisible);
            Assert.Equal(refused ? "Photos" : "", box.Text);
            Assert.Single(sent);
        }));

    /// <summary>Only a new destination or leaving Files retires the editor, not changing the listing.</summary>
    [Theory, InlineData("accounts"), InlineData("folder"), InlineData("hidden"), InlineData("unloaded"), InlineData("search")]
    public void Folder_editor_belongs_to_the_open_location(string change) => wpf.Run(_ =>
        WithFolderEditor((view, _, sign, popup, box) =>
        {
            var vm = (FilesViewModel)view.DataContext;
            box.Text = "Draft";
            vm.ShowDeleted = true;
            Assert.True(popup.IsOpen);
            Assert.Equal("Draft", box.Text);
            var window = Window.GetWindow(view);
            var list = (ListBox)view.FindName("List");
            FocusManager.SetFocusedElement(window, list);
            switch (change)
            {
                case "accounts":
                    vm.Go.Execute(vm.AccountsRoot);
                    break;
                case "folder":
                    vm.Go.Execute(new Location("account", "Other"));
                    break;
                case "hidden":
                    vm.SetVisible(false);
                    break;
                case "unloaded":
                    window.Content = null;
                    break;
                case "search":
                    vm.Search = "Photos";
                    vm.SubmitSearch.Execute(null);
                    break;
            }
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.False(popup.IsOpen);
            Assert.False(sign.IsFocused);
            if (change is "accounts" or "search") Assert.False(sign.IsVisible);
        }));

    /// <summary>Escape returns focus to the sign, where the page receives Refresh.</summary>
    [Fact]
    public void Folder_editor_returns_shortcuts_to_files() => wpf.Run(_ =>
        WithFolderEditor((view, source, sign, popup, box) =>
        {
            Press(box, Key.Escape);
            Assert.False(popup.IsOpen);
            var focused = FocusManager.GetFocusedElement(Window.GetWindow(view));
            Assert.Same(sign, focused);
            var before = source.Reads.Count;
            Press((UIElement)focused, Key.F5);
            Assert.Single(source.Reads.Skip(before), read => read.Input is FolderChildren { Path: "Parent" });
        }));

    private static void Press(UIElement target, Key key)
    {
        var input = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target), Environment.TickCount, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(input);
        if (!input.Handled)
        {
            input.RoutedEvent = Keyboard.KeyDownEvent;
            target.RaiseEvent(input);
        }
        Assert.True(input.Handled);
    }

    private static void WithFolderEditor(Action<FilesView, FilesReadTests.Source, Button, Popup, TextBox> test)
    {
        var source = new FilesReadTests.Source { Children = [new("Sample", true)] };
        var actions = new RecordingExternalActions();
        var vm = new FilesViewModel(source, new ConnectionsViewModel(source, actions), actions, () => { }, () => { });
        vm.Visit(new("account", "Parent"));
        vm.SetVisible(true);
        var view = new FilesView { DataContext = vm };
        try
        {
            WithView(view, _ =>
            {
                var header = (FrameworkElement)view.FindName("Header");
                var buttons = Buttons(header).Where(b => b.IsVisible).ToArray();
                var sign = Assert.Single(buttons, b => Equals(b.ToolTip, ClientText.Get(ClientKey.NewFolderAction)));
                var upload = Array.FindIndex(buttons, b => b.Command == vm.UploadPicker);
                Assert.True(upload >= 0);
                Assert.Same(vm.UploadFolder, buttons[upload + 1].Command);
                Assert.Same(sign, buttons[upload + 2]);
                Assert.Equal(["uploadFile", "uploadFolder", "newFolder"], buttons.Skip(upload).Take(3)
                    .Select(b => Assert.IsType<CommandGlyph>(b.Content).IconName));
                Assert.Equal(sign.ToolTip, System.Windows.Automation.AutomationProperties.GetName(sign));
                Assert.DoesNotContain(Buttons(view), b => b.Command == vm.NewFolder);
                OverflowMenuButtonTests.Invoke(sign);
                var popup = Assert.Single(FindVisualChildren<Popup>(view), p => p.IsOpen);
                Assert.Same(sign, popup.PlacementTarget);
                Assert.False(popup.StaysOpen);
                var box = Assert.Single(FindVisualChildren<TextBox>(popup.Child));
                Assert.True(box.IsFocused);
                test(view, source, sign, popup, box);
            });
        }
        finally { vm.SetVisible(false); }
    }

    private static IEnumerable<ContextMenu> OpenMenus() => PresentationSource.CurrentSources.Cast<PresentationSource>()
        .Where(source => source.RootVisual != null).SelectMany(source => FindVisualChildren<ContextMenu>(source.RootVisual)).Where(menu => menu.IsOpen);
}
