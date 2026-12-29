using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Massdex.SyncShark.Desktop.ViewModels.Home;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The pair picker on Home: its choices, its selection and what follows it.</summary>
[Collection(nameof(WpfCollection))]
public sealed class HomePickerTests(WpfTestApp wpf)
{
    /// <summary>Pairs of several accounts can be told apart.</summary>
    [Fact]
    public void Home_selector_and_folder_cards_show_the_account_label() => wpf.Run(_ => WithHomeWindow((host,shell,main) =>
    {
        var accounts = Assert.Single(FindVisualChildren<ComboBox>(main), box => box.DataContext == shell && box.ItemsSource is IEnumerable<KeyValuePair<string,string>>);
        Assert.Equal("Value", TextSearch.GetTextPath(accounts));
        Assert.Equal(string.Empty, accounts.SelectedValue);
        Assert.Contains(shell.AccountOptions, option => option.Key == TestHost.WorkAccountId && option.Value == "Work account");
        var selector=Assert.Single(FindVisualChildren<ComboBox>(main), box => box.DataContext == shell.CurrentViewModel && box.SelectedItem is PairOption);
        selector.SelectedValue=TestHost.DesignPairId;
        var pair=Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(shell.CurrentViewModel).Selected!.Definition;
        Assert.Equal(pair.Id,Assert.IsType<PairOption>(selector.SelectedItem).PairId);
        Assert.Contains("Work account", selector.ToolTip?.ToString());
        shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==shell.PairsPage); main.UpdateLayout();
        Assert.Contains(FindVisualChildren<TextBlock>(main),line=>line.Text==$"{pair.LocalRoot}{Environment.NewLine}Work account: {pair.RemoteRoot}");
    }));

    /// <summary>The closed list shows the name of the chosen pair.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Closed_pair_picker_renders_selected_pair_name(bool notices) => wpf.Run(_ => WithHomeWindow((host,shell,main) =>
    {
        if (notices) shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel is Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel);
        main.UpdateLayout();
        var picker=notices ? OpenPairFilter(main) : FindVisualChildren<ComboBox>(main).Single(box=>box.SelectedItem is PairOption);
        picker.SelectedValue=TestHost.ArchivePairId;
        var pair=Assert.IsType<PairOption>(picker.SelectedItem);
        host.Commands.Call("pair.update",new PairUpdate(pair.PairId,Name:"Updated pair")).GetAwaiter().GetResult();
        main.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        main.UpdateLayout();
        Assert.Equal(pair.PairId,picker.SelectedValue);
        Assert.Equal("Updated pair",Assert.IsType<PairOption>(picker.SelectedItem).Name);
        if (!notices) {
            Assert.Contains("Updated pair", picker.ToolTip.ToString());
            picker.IsDropDownOpen = true; main.UpdateLayout();
            var item = (ComboBoxItem)picker.ItemContainerGenerator.ContainerFromItem(picker.SelectedItem);
            Assert.Contains(FindVisualChildren<TextBlock>(item), text => text.Text == "Updated pair");
            return;
        }
        var presenter=(ContentPresenter)picker.Template.FindName("SelectedContent",picker);
        var label=Assert.Single(FindVisualChildren<TextBlock>(presenter));
        Assert.Equal("Updated pair",label.Text); Assert.True(label.IsVisible && label.ActualWidth>0);
    }));

    /// <summary>A status update does not change the chosen pair.</summary>
    [Fact]
    public void Home_selector_keeps_the_non_first_pair_when_status_replaces_it() => wpf.Run(_ =>
    {
        var host = TestHost.CreateHost();
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        shell.LoadAsync().GetAwaiter().GetResult();
        var main = new MainWindow { DataContext = shell, ShowActivated = false, ShowInTaskbar = false };
        try {
            main.Show(); main.UpdateLayout();
            var selector = Assert.Single(FindVisualChildren<ComboBox>(main), box => box.DataContext == shell.CurrentViewModel && box.SelectedItem is PairOption);
            selector.SelectedValue = TestHost.ArchivePairId;
            var choice = Assert.IsType<PairOption>(selector.SelectedItem);
            Assert.Equal(choice.PairId,Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(shell.CurrentViewModel).SelectedPairId);
            const string renamed = "Renamed pair";
            // The command replaces the pair record and signals a real shell status refresh.
            host.Commands.Call("pair.update", new PairUpdate(choice.PairId, Name: renamed)).GetAwaiter().GetResult();
            main.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var selected = Assert.IsType<PairOption>(selector.SelectedItem);
            Assert.Equal(choice.PairId, selected.PairId);
            Assert.Equal(renamed, selected.Name);
            Assert.Equal(ClientText.Format(ClientKey.PairAccountFormat,renamed,"Work account"), selector.ToolTip);
        } finally { main.Hide(); main.DataContext = null; main.Close(); }
    });

    /// <summary>Both pickers offer the same ordered choices, All Pairs first.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Home_and_activity_put_all_pairs_first(string theme) => wpf.Run(theme,_=>
            WithHomeWindow((host,shell,main) =>
            {
                var picker=FindVisualChildren<ComboBox>(main).Single(c=>c.SelectedItem is PairOption);
                Assert.Equal("link",picker.Tag); // The sign that Pairs has in the navigation.
                picker.IsDropDownOpen=true; main.UpdateLayout();
                var popup=(Popup)picker.Template.FindName("PART_Popup",picker);
                popup.Child.UpdateLayout(); FolderChangesRenderTests.PictureFile((FrameworkElement)popup.Child,"Home-pair-picker",theme);
                var ids=picker.Items.Cast<PairOption>().Select(p=>p.PairId).ToArray();
                Assert.Equal(string.Empty,ids[0]);
                picker.IsDropDownOpen=false; shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==shell.Runs);
                Assert.Equal(shell.Runs.PairOptions.Select(p=>p.PairId),ids);
            }));

    /// <summary>An open picker keeps its choices stable while the card and commands use the latest pair facts.</summary>
    [Fact]
    public void Open_home_picker_keeps_its_items_but_commands_and_card_follow_fresh_rows() => wpf.Run(_=>{
        var a=TestHost.Pair("a","Pair A",@"C:\A","/A","account") with {CurrentLog="first",Activity=new(global::SyncShark.Core.Contracts.PairActivityKind.ReadFile,ReadPath:"First.txt")};
        var b=a with {Definition=a.Definition with {Id="b",Name="Pair B"},Notices=1,Activity=a.Activity! with {ReadPath="Other.txt"}};
        var host=new StatusPairsHost(new([a,b])); host.Set(a,b);
        string? noticeTarget=null;
        var home=new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host,_=>Task.CompletedTask,_=>{},id=>noticeTarget=id, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions());
        var status=TestHost.ReadStatusAsync(TestHost.CreateHost()).GetAwaiter().GetResult(); home.ApplyStatus(status,false); home.SelectedPairId="a"; home.ShowActivity(true);
        var view=new Massdex.SyncShark.Desktop.Views.Home.HomeView {DataContext=home}; var win=new Window {Content=view,ShowActivated=false,ShowInTaskbar=false};
        try {
            win.Show(); win.UpdateLayout(); var picker=FindVisualChildren<ComboBox>(view).Single(c=>c.SelectedValuePath=="PairId");
            picker.IsDropDownOpen=true; var options=picker.ItemsSource; var first=picker.SelectedItem;
            int publishes=0; home.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(home.PairOptions)) publishes++;};
            void Apply(params PairInfo[] rows) { host.Set(rows); home.ApplyStatus(status,false); win.UpdateLayout(); }
            Apply(a,b); a=a with {Activity=a.Activity! with {ReadPath="Latest.txt"}}; Apply(a,b);
            Assert.Same(first,picker.SelectedItem); Assert.Same(options,picker.ItemsSource); Assert.Same(host.Pairs.First(),home.Selected);
            Assert.Equal("Reading 1 file",home.PairState); Assert.Equal("Latest.txt",home.Selected!.Activity!.ReadPath); picker.SelectedValue="b"; Assert.Equal("b",home.SelectedPairId);
            home.NoticesPage.Execute(null); Assert.Equal("b",noticeTarget);
            Assert.Equal("Other.txt",home.Selected!.Activity!.ReadPath); Assert.NotNull(home.NoticeCountText); Assert.Equal("b",Assert.IsType<PairOption>(picker.SelectedItem).PairId);
            picker.SelectedValue="a"; Assert.Equal("Latest.txt",home.Selected!.Activity!.ReadPath); Assert.Null(home.NoticeCountText); Assert.Same(first,picker.SelectedItem);
            a=a with {ProblemText="Check connection"}; Apply(a,b); Assert.Equal(a.ProblemText,home.Selected!.ProblemText); Assert.Equal(0,publishes); Assert.Same(options,picker.ItemsSource);
            a=a with {Definition=a.Definition with {Name="Updated pair"}}; Apply(a,b); Assert.Equal(1,publishes); Assert.Equal("a",picker.SelectedValue); Assert.Equal("Updated pair",Assert.IsType<PairOption>(picker.SelectedItem).Name);
            picker.SelectedValue=string.Empty; win.UpdateLayout(); Assert.Equal(ClientText.Get(ClientKey.AllPairs),picker.ToolTip);
            picker.SelectedValue="a"; Apply(b); Assert.Equal("b",picker.SelectedValue); Apply(); Assert.Null(picker.SelectedItem); Assert.Null(home.SelectedPairId); Assert.Null(home.Card);
        } finally { home.ShowActivity(false); win.Close(); }
    });
}
