using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.Tests.Views;

public sealed partial class XamlSmokeTests
{
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Pair_settings_targets_the_open_pair_and_reports_refusal_inline(string theme) => wpf.Run(app => {
        var prior=app.Resources.MergedDictionaries[0];
        var host=TestHost.CreateHost(); using var themes=RenderThemes(app);
        using var shell=RenderShell(host,themes);
        var window=new MainWindow {DataContext=shell,ShowActivated=false,ShowInTaskbar=false};
        try {
            app.Resources.MergedDictionaries[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
            shell.LoadAsync().GetAwaiter().GetResult();
            var page=shell.PairsPage;
            shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==page);
            var first=page.Selected!.Definition;
            page.SelectPair(TestHost.TeamPairId); Assert.NotEqual(first.Id,page.Selected!.Definition.Id);
            window.Show(); window.UpdateLayout();
            var tabs=FindVisualChildren<TabControl>(window).Single(t=>t.IsVisible && t.Items.OfType<TabItem>().Any(i=>Equals(i.Header,ClientText.Get(ClientKey.Exclusions))));
            var sections=tabs.Items.Cast<TabItem>().ToArray();
            Assert.Equal(new[]{"FolderTab","PairStorage","Exclusions","SettingsPage"}.Select(ClientText.Get),sections.Select(t=>t.Header));
            tabs.SelectedItem=sections[^1]; window.UpdateLayout();
            var combo=Assert.Single(FindVisualChildren<ComboBox>(tabs),c=>c.IsVisible && System.Windows.Automation.AutomationProperties.GetName(c)==ClientText.Get(ClientKey.ExplorerIcon));
            Assert.True(combo.IsEnabled); // a saved pair's Explorer icon can be changed
            var editor=page.ExplorerIcon; bool old=editor.Value;
            Capture((FrameworkElement)window.Content,$"PairSettings-{theme}");
            host.Commands.StartupRefusal="The host is unavailable."; combo.SelectedValue=!old;
            window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);window.UpdateLayout();
            Assert.Equal(old,combo.SelectedValue); Assert.Contains(FindVisualChildren<TextBlock>(tabs),t=>t.IsVisible && t.Text.Contains(host.Commands.StartupRefusal));
            Assert.False(page.HasError);host.Commands.StartupRefusal=null; combo.SelectedValue=!old; window.UpdateLayout();
            Assert.Equal(!old,editor.Value);Assert.False(editor.HasError);
            Assert.Equal(!old,host.Commands.Pairs.Single(p=>p.Definition.Id==TestHost.TeamPairId).Definition.Rules.DropboxIcon);
            Assert.Equal(first.Rules.DropboxIcon,host.Commands.Pairs.Single(p=>p.Definition.Id==first.Id).Definition.Rules.DropboxIcon);
            tabs.SelectedItem=sections[^2]; window.UpdateLayout();
            var list=FindVisualChildren<ListBox>(tabs).Single(l=>l.IsVisible);
            Assert.Equal(nameof(page.LoadingExclusions),list.GetBindingExpression(FrameworkElement.TagProperty)!.ParentBinding.Path.Path);
            Assert.True(SpinWait.SpinUntil(()=>{window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);return list.HasItems;},TimeSpan.FromSeconds(5)));
            Assert.NotEmpty(list.Items);window.UpdateLayout();Capture((FrameworkElement)window.Content,$"PairExclusions-{theme}");
            var common=Assert.Single(FindVisualChildren<OverflowMenuButton>(tabs),b=>b.IsVisible && Equals(b.ToolTip,ClientText.Get(ClientKey.CommonRules)));
            Assert.IsType<CommandGlyph>(common.Content); // The words are in the tooltip and the accessible name only.
            Assert.Equal(common.ToolTip,System.Windows.Automation.AutomationProperties.GetName(common));
        } finally {window.Hide();window.DataContext=null;window.Close();app.Resources.MergedDictionaries[0]=prior;}
    });
}
