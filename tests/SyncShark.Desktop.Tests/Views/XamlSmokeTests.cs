using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Massdex.SyncShark.Desktop.Views.Dialogs;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Runs;
using Massdex.SyncShark.Desktop.Views.Shared;
using Massdex.SyncShark.Desktop.Views.Tray;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Every window and view loads its real XAML and resources, and a real binding reaches a button.</summary>
[Collection(nameof(WpfCollection))]
public sealed partial class XamlSmokeTests(WpfTestApp wpf)
{
    [Fact]
    public void Workspace_windows_and_bound_pair_and_run_views_load_with_application_resources()
    {
        wpf.Run(application =>
        {
            var host = TestHost.CreateHost();
            var shell = new ShellViewModel(host, new SynchronousDispatcher(),
                new RecordingDialogService(), new RecordingExternalActions(), ReleasedCommandHost.Sample());
            shell.LoadAsync().GetAwaiter().GetResult();

            var main = new MainWindow { DataContext = shell };
            var folderPairs = new PairsView { DataContext = shell.PairsPage };
            shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==shell.Runs);
            var runs = new RunsView { DataContext = shell.Runs };
            var detail = Assert.IsType<ContentControl>(runs.FindName("Panel"));
            var add = new PairEditor {DataContext=shell.PairsPage};
            var status = TestHost.ReadStatusAsync(host).GetAwaiter().GetResult();
            var confirm = new ConfirmWindow(new ConfirmRequest("Title", "Message", "Confirm", "Cancel",
                true));
            Layout((FrameworkElement)confirm.Content);
            Assert.IsType<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(confirm.Footer.ConfirmButton.Content);
            Assert.Equal("Confirm", System.Windows.Automation.AutomationProperties.GetName(confirm.Footer.ConfirmButton));
            Assert.Equal("Cancel", confirm.Footer.CancelButton.ToolTip);
            Assert.True(confirm.Footer.CancelButton.IsDefault && confirm.Footer.CancelButton.IsCancel);
            Assert.Same(confirm.Footer.CancelButton.Style, confirm.Footer.ConfirmButton.Style.BasedOn);
            Assert.Same(confirm.FindResource("AttentionBrush"), confirm.Footer.ConfirmButton.Foreground);
            Assert.Same(confirm.Footer.ConfirmButton.Foreground, FindVisualChildren<System.Windows.Shapes.Path>(confirm.Footer.ConfirmButton).Single().Stroke);
            var discard = new ConfirmWindow(new ConfirmRequest("Title", "Message", "Save", "Cancel", false, "Discard", IsAlternateDestructive: true));
            Assert.Same(confirm.Footer.ConfirmButton.Style, discard.Footer.AlternateButton.Style);
            Assert.Same(confirm.Footer.CancelButton.Style, discard.Footer.ConfirmButton.Style);
            var tray = new TrayFlyoutWindow { DataContext = shell.Tray };

            Assert.Equal(414, tray.Width);
            Assert.Equal(620, tray.Height);
            var rail = Assert.IsType<ColumnDefinition>(main.FindName("Sidebar"));
            var toggle = Assert.IsType<Button>(main.FindName("RailToggle"));
            Layout((FrameworkElement)main.Content);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(58, rail.Width.Value);
            Layout((FrameworkElement)main.Content);
            var nav=(ListBox)main.FindName("Rail");
            Assert.Equal(shell.Navigation.Count, nav.Items.Count);
            foreach(var entry in nav.Items) {
                var item=Assert.IsType<ListBoxItem>(nav.ItemContainerGenerator.ContainerFromItem(entry));
                var icon=Assert.Single(FindVisualChildren<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(item));
                Assert.Equal(Visibility.Collapsed, Assert.Single(FindVisualChildren<TextBlock>(item)).Visibility);
                Assert.Equal(0,item.Padding.Left); Assert.Equal(new Thickness(0),icon.Margin);
                var left=icon.TranslatePoint(new Point(),item).X;
                Assert.True(left>=0 && left+icon.ActualWidth<=item.ActualWidth);
                Assert.InRange(Math.Abs(2*left+icon.ActualWidth-item.ActualWidth),0,2);
            }
            Layout((FrameworkElement)main.Content);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(196, rail.Width.Value);

            Layout(folderPairs);
            var openCard=Assert.Single(FindVisualChildren<ListBoxItem>(folderPairs),item=>item.IsSelected);
            var editor=Assert.Single(FindVisualChildren<Massdex.SyncShark.Desktop.Views.FolderPairs.PairEditor>(openCard));
            var picker=(ComboBox)editor.FindName("PairAccount");
            Assert.Same(folderPairs.FindResource("AccountPicker"),picker.Style);
            Assert.Contains(FindVisualChildren<ComboBox>((FrameworkElement)main.Content),box=>box.Name=="Account" && ReferenceEquals(box.Style,picker.Style));
            Assert.DoesNotContain(FindVisualChildren<TextBlock>(editor),text=>text.IsVisible && (ReferenceEquals(text.Style,folderPairs.FindResource("Caption")) || ReferenceEquals(text.Style,folderPairs.FindResource("SubTitle"))));
            var pairSettings=((Panel)editor.FindName("PairSettings")).Children;
            var firstSync=Assert.IsType<ContentControl>(pairSettings[0]); Assert.Same(folderPairs.FindResource("FirstSyncChoices"),firstSync.ContentTemplate); // the same first-sync body as the dialogs
            Assert.All(pairSettings.Cast<UIElement>().Skip(1),row=>Assert.IsType<Massdex.SyncShark.Desktop.Presentation.SettingRow>(row)); // the app Settings page's own row, nothing laid out again
            var editorTabs=FindVisualChildren<TabControl>(editor).First(); editorTabs.SelectedIndex=3; folderPairs.UpdateLayout();
            FirstSyncRendered(firstSync,folderPairs.FindResource(typeof(Massdex.SyncShark.Desktop.Presentation.SettingRow))); editorTabs.SelectedIndex=0; folderPairs.UpdateLayout();
            var choiceDialog=new ConfirmWindow(new ConfirmRequest("Title","Message","Confirm","Cancel",true,Choices:new SyncChoices())); Layout((FrameworkElement)choiceDialog.Content);
            FirstSyncRendered((FrameworkElement)choiceDialog.Content,folderPairs.FindResource("StackedSettingRow"));
            var actions=FindVisualChildren<Button>(folderPairs).First(button=>button.ContextMenu?.Style==folderPairs.FindResource("WorkspaceMenu") && button.DataContext is PairInfo);
            Assert.Contains(actions.ContextMenu.Items.OfType<Separator>(),_=>true);
            Assert.NotEmpty(actions.ContextMenu.Items.OfType<MenuItem>());
            Assert.All(actions.ContextMenu.Items.OfType<MenuItem>(),item=>Assert.IsType<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(item.Icon));
            Assert.Contains(FindVisualChildren<Button>(folderPairs),
                button => ReferenceEquals(button.Command, shell.PairsPage.Add));
            Assert.Contains(FindVisualChildren<Button>(folderPairs),
                button => ReferenceEquals(button.Command, shell.PairsPage.SyncAll));

            AssertDetailPanel(runs, shell.Runs, detail);
            var placementFlyout = new TrayFlyoutWindow { DataContext = shell.Tray };
            placementFlyout.ShowNearCursor(_ => false);
            Assert.False(placementFlyout.IsVisible);
            placementFlyout.ShowNearCursor(_ => true);
            Assert.True(placementFlyout.IsVisible);
            placementFlyout.Close();
            Layout(runs);
            var runsWindow = new Window { Content = runs, ShowActivated = false, ShowInTaskbar = false }; runsWindow.Show(); runsWindow.UpdateLayout();
            var selector = OpenPairFilter(runs);
            selector.SelectedItem = shell.Runs.PairOptions.Single(p => p.PairId == TestHost.ArchivePairId);
            shell.Runs.SyncNowCommand.Execute(null);
            Assert.Equal(shell.Runs.SelectedPair!.Name+": "+"Repair completed: 2 marked for sync", shell.Runs.ActionMessage);
            Assert.Same(shell.Runs.SelectedPair, selector.SelectedItem); runsWindow.Close();

            GC.KeepAlive(new object[]
            {
                main, folderPairs, runs, detail, add, confirm, tray,
            });
        });
    }

    [Fact]
    public void Detached_menu_and_generated_stock_entry_report_default_templates() => wpf.Run(_ =>
    {
        var menu = new ContextMenu(); menu.Items.Add("Example"); menu.IsOpen=true;
        try { menu.UpdateLayout(); Assert.Equal(BaseValueSource.DefaultStyle,TemplateSource(menu));
            var entry=Assert.IsType<MenuItem>(menu.ItemContainerGenerator.ContainerFromIndex(0)); Assert.Equal(BaseValueSource.DefaultStyle,TemplateSource(entry));
        } finally {menu.IsOpen=false;}
    });

    [Fact]
    public void Render_check_shell_routes_to_the_Settings_view() => wpf.Run(app =>
    {
        var host = TestHost.CreateHost();
        using var themes = RenderThemes(app);
        using var shell = RenderShell(host, themes);
        shell.SelectedNavigation = Assert.Single(shell.Navigation, n => n.ViewModel is global::Massdex.SyncShark.Desktop.ViewModels.Settings.SettingsViewModel);
        var main = new MainWindow { DataContext = shell, ShowActivated = false, ShowInTaskbar = false };
        try { main.Show(); main.UpdateLayout(); Assert.Single(FindVisualChildren<global::Massdex.SyncShark.Desktop.Views.Settings.SettingsView>(main)); }
        finally { main.DataContext = null; main.Close(); }
    });

    internal static void WithHomeWindow(Action<FakeHostClient,ShellViewModel,MainWindow> check)
    {
        var host=TestHost.CreateHost();
        using var shell=RenderShell(host);
        shell.LoadAsync().GetAwaiter().GetResult();
        var main=new MainWindow { DataContext=shell, ShowActivated=false, ShowInTaskbar=false };
        try {
            main.Show();
            main.UpdateLayout();
            check(host,shell,main);
        } finally { main.Hide(); main.DataContext=null; main.Close(); }
    }

    internal static ThemeService RenderThemes(App app) => new(app, System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString(), "theme.txt"));

    /// <summary>Runs this with a theme file of its own in this theme, and gives the app its colours back.</summary>
    internal static void WithThemes(App app, ThemeMode mode, Action<ThemeService> check)
    {
        var directory = System.IO.Directory.CreateTempSubdirectory(); var palette = app.Resources.MergedDictionaries[0];
        try
        {
            using var themes = new ThemeService(app, System.IO.Path.Combine(directory.FullName, "theme.txt")); themes.Select(mode);
            check(themes);
        }
        finally { app.Resources.MergedDictionaries[0] = palette; directory.Delete(true); }
    }

    internal static ShellViewModel RenderShell(FakeHostClient host, ThemeService? themes = null) =>
        new(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands, themes);

    private static BaseValueSource TemplateSource(Control control) => DependencyPropertyHelper.GetValueSource(control, Control.TemplateProperty).BaseValueSource;

    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Workspace_surfaces_and_detached_popups_have_house_templates(string theme) => wpf.Run(theme, app =>
    {
        var host = TestHost.CreateHost();
        using var themes = RenderThemes(app);
        using var shell = RenderShell(host, themes);
        var main = new MainWindow { DataContext = shell, ShowActivated = false, ShowInTaskbar = false };
        var tray = new TrayFlyoutWindow { DataContext = shell.Tray, ShowActivated = false, ShowInTaskbar = false };
        var dialog = new ConfirmWindow(new ConfirmRequest("Title","Message","OK","Cancel",false)) { ShowActivated=false,ShowInTaskbar=false };
        var findings = new HashSet<string>();
        try {
            shell.LoadAsync().GetAwaiter().GetResult(); main.Show();
            Assert.Contains(shell.Navigation, n => n.ViewModel is Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel);
            foreach (var item in shell.Navigation) {
                shell.SelectedNavigation = item; var name = item.ViewModel.GetType().Name; Surface(main,name);
                if (item.ViewModel is Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel files) { files.ToggleView.Execute(null); Surface(main,name+"-grid"); }
                foreach (var tabs in FindVisualChildren<TabControl>(main).Where(c=>c.IsVisible).ToArray()) {
                    for (int i=0;i<tabs.Items.Count;i++) { tabs.SelectedIndex=i; Surface(main,name+"-tab"+i); }
                }
            }
            var source=new global::Massdex.SyncShark.Desktop.Tests.ViewModels.FilesReadTests.Source {Children=[new("Note.txt",false),new("Reports",true)]};
            var actions=new RecordingExternalActions();
            var fileModel=new global::Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel(source,new global::Massdex.SyncShark.Desktop.ViewModels.Connections.ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
            fileModel.Scope("account");fileModel.Visit(new("account","Parent/Child/Deep"));fileModel.SetVisible(true);
            var filesView=new global::Massdex.SyncShark.Desktop.Views.Files.FilesView {DataContext=fileModel};
            var filesWindow=new Window {Content=filesView,Width=900,Height=600,ShowActivated=false,ShowInTaskbar=false};
            try {filesWindow.Show(); filesWindow.UpdateLayout(); var path=(ItemsControl)filesView.FindName("Breadcrumb");path.Width=1; filesWindow.UpdateLayout();
                var list=(ListBox)filesView.FindName("List");Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(0));list.SelectedIndex=0;Surface(filesWindow,"Files-list-overflow");
                fileModel.ToggleView.Execute(null);filesWindow.UpdateLayout();Assert.NotNull(((ListBox)filesView.FindName("Bands")).ItemContainerGenerator.ContainerFromIndex(0));Surface(filesWindow,"Files-grid-overflow");
            } finally {fileModel.SetVisible(false); filesWindow.Close();}
            tray.Show(); Surface(tray,"Tray");
            OpenMenu(TrayMenu.Build(shell.Tray), main,"Tray-right-click");
            dialog.Show(); Surface(dialog,"Confirm");
            shell.PairsPage.Add.ExecuteAsync().GetAwaiter().GetResult();
            var form = new PairEditor { DataContext = shell.PairsPage };
            var window = new Window { Content=form, ShowActivated=false,ShowInTaskbar=false }; try { window.Show(); Surface(window,"AddPair"); } finally { window.Close(); }
            Assert.Empty(findings);
        } finally { dialog.Close(); tray.Close(); main.Hide(); main.DataContext=null; main.Close(); }

        void Inspect(FrameworkElement root, string name) {
            root.UpdateLayout();
            var checkedControls = FindVisualChildren<Control>(root).Prepend(root as Control).OfType<Control>().Where(c => global::Massdex.SyncShark.Desktop.Tests.Layout.SourceTextFenceTests.HouseKind(c.GetType())).ToArray();
            if (checkedControls.Length == 0) findings.Add($"{name} / {theme}: no house control was checked");
            foreach(var c in checkedControls) {
                var source = TemplateSource(c);
                if (source == BaseValueSource.DefaultStyle) findings.Add($"{name} / {theme}: {c.GetType().Name} {c.Name} {source}");
                if (c is MenuItem m && (m is not Massdex.SyncShark.Desktop.Presentation.WorkspaceMenuItem || m.Icon is not Massdex.SyncShark.Desktop.Presentation.CommandGlyph || string.IsNullOrWhiteSpace(m.Header?.ToString()))) findings.Add($"{name} / {theme}: missing house menu item, icon or label");
            }
        }
        void Surface(Window window,string name) {
            window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle); window.UpdateLayout(); Inspect((FrameworkElement)window.Content,name);
            InspectChoices(window,name);
            foreach(var header in FindVisualChildren<PageHeader>(window).Where(h=>h.IsVisible)) {
                if (header.Filters.FindName("Funnel") is not Button {IsVisible:true} opener) continue;
                opener.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var popup=(Popup)header.Filters.FindName("FilterPopup"); try { Assert.True(popup.IsOpen); var child=(FrameworkElement)popup.Child; Inspect(child,name+"-filter"); InspectChoices(child,name+"-filter"); } finally { popup.IsOpen=false; }
            }
        }
        void InspectChoices(FrameworkElement root,string name) {
            var anchorTip = FindVisualChildren<FrameworkElement>(root).FirstOrDefault(e=>e.IsVisible && e.ToolTip!=null);
            if (anchorTip!=null) {
                var tip=anchorTip.ToolTip as ToolTip ?? new ToolTip {Content=anchorTip.ToolTip}; tip.PlacementTarget=anchorTip; tip.IsOpen=true;
                try { Inspect(tip,name+"-tooltip"); } finally { tip.IsOpen=false; }
            }
            foreach(var box in FindVisualChildren<ComboBox>(root).Where(b=>b.IsVisible && b.IsEnabled).ToArray()) {
                box.IsDropDownOpen=true; try { if(box.Template.FindName("PART_Popup",box) is Popup {Child:FrameworkElement child}) Inspect(child,name+"-picker"); } finally {box.IsDropDownOpen=false;}
            }
            foreach(var anchor in FindVisualChildren<FrameworkElement>(root).Where(c=>c.IsVisible && c.ContextMenu!=null).ToArray()) OpenMenu(anchor.ContextMenu,anchor,name+"-menu");
        }
        void OpenMenu(ContextMenu menu,FrameworkElement anchor,string name) {
            menu.PlacementTarget=anchor; menu.IsOpen=true;
            try { Inspect(menu,name); Submenus(menu.Items,name); } finally { menu.IsOpen=false; }
        }
        void Submenus(ItemCollection items,string name) {
            foreach (var item in items.OfType<MenuItem>().Where(m=>m.HasItems && m.IsVisible)) {
                item.IsSubmenuOpen=true;
                try { if(item.Template.FindName("PART_Popup",item) is Popup {Child:FrameworkElement child}) { Inspect(child,name+"-submenu"); Submenus(item.Items,name+"-submenu"); } } finally {item.IsSubmenuOpen=false;}
            }
        }
    });

    internal static ComboBox OpenPairFilter(FrameworkElement page)
    {
        var header = FindVisualChildren<PageHeader>(page).Single();
        var height = header.ActualHeight;
        ((Button)header.Filters.FindName("Funnel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var popup = (Popup)header.Filters.FindName("FilterPopup");
        header.Dispatcher.Invoke(() => {},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        ((FrameworkElement)popup.Child).UpdateLayout(); page.UpdateLayout();
        Assert.True(popup.IsOpen); Assert.Equal(height,header.ActualHeight);
        var clear = FindVisualChildren<Button>(popup.Child).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == ClientText.Get(ClientKey.Clear));
        Assert.Same(header.FindResource("LinkButton"), clear.Style); Assert.Same(header.FindResource("Ink"), clear.Foreground);
        Assert.Equal("close", Assert.Single(FindVisualChildren<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(clear)).IconName);
        var picker = FindVisualChildren<ComboBox>(popup.Child).Single(box => box.Name is "Pair" or "NoticePair");
        var search = (TextBox)header.Filters.FindName("SearchField");
        if (search.IsVisible) {
            Assert.Equal(picker.ActualHeight, search.ActualHeight);
            Assert.All(FindVisualChildren<ComboBox>(popup.Child), box => Assert.True(box.TranslatePoint(new Point(), search).Y >= search.ActualHeight));
        }
        // Escape from inside the box closes it; the funnel opens it again.
        picker.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(popup.Child), 0, System.Windows.Input.Key.Escape) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
        Assert.False(popup.IsOpen);
        ((Button)header.Filters.FindName("Funnel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        header.Dispatcher.Invoke(() => {},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Assert.True(popup.IsOpen);
        return picker;
    }

    // Both first-sync choices render, each in a setting row laid out by rowStyle (directly or as the host's base style).
    internal static void FirstSyncRendered(FrameworkElement scope,object rowStyle)
    {
        foreach (var key in new[] { "DiffersChoice", "OneSideChoice" })
        {
            var box = Assert.Single(FindVisualChildren<ComboBox>(scope), b => ReferenceEquals(b.Style, scope.FindResource(key)));
            Assert.NotEmpty(box.Items); Assert.NotNull(box.SelectedItem); Assert.False(string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(box)));
            var style = Assert.IsType<Massdex.SyncShark.Desktop.Presentation.SettingRow>(box.Parent).Style;
            Assert.Same(rowStyle, style.BasedOn ?? style);
        }
    }

    internal static void Settle(Window window)
    {
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    internal static void Layout(FrameworkElement element)
    {
        element.ApplyTemplate();
        element.Measure(new Size(1200, 800));
        element.Arrange(new Rect(0, 0, 1200, 800));
        element.UpdateLayout();
    }

    private static void AssertDetailPanel(RunsView view, RunsViewModel model, ContentControl panel)
    {
        var row = new RunLineRowViewModel(new RunLine(1,"file changed",false), new PairOption("pair","Pair A"));
        model.Detail = row;
        Layout(view);
        Assert.Same(row, panel.Content);
        Assert.Same(view.FindResource("DetailPanel"), panel.ContentTemplate);
        Assert.Contains(FindVisualChildren<TextBlock>(panel), text => text.Text == row.PairName);
    }

    internal static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }
}
