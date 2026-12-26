using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>What a list or folder shows while its rows are read.</summary>
[Collection(nameof(WpfCollection))]
public sealed class LoadingRowsTests(WpfTestApp wpf)
{
    /// <summary>The loading sign stands where the first child will be.</summary>
    [Fact]
    public void An_expanding_folder_displays_one_loading_row_where_its_child_will_appear() => wpf.Run(app =>
    {
        dynamic node=new System.Dynamic.ExpandoObject(); node.Expanded=false; node.Loading=true;
        var folder=new TreeViewItem { Header="Folder", DataContext=node };
        var child=new TreeViewItem {Header="Child"}; folder.Items.Add(child);
        var window=new Window {Content=new TreeView {Items={folder}}, ShowInTaskbar=false, ShowActivated=false};
        try {
            window.Show(); folder.IsExpanded=true; window.UpdateLayout();
            var fin=Assert.Single(FindVisualChildren<Image>(folder),image=>image.IsVisible);
            var header=FindVisualChildren<TextBlock>(folder).Single(b=>b.Text=="Folder");
            var position=fin.TranslatePoint(new Point(),folder); var label=header.TranslatePoint(new Point(),folder);
            Assert.True(position.X>label.X && position.Y>=label.Y+header.ActualHeight);
            Assert.Contains(FindVisualChildren<TextBlock>(folder),b=>b.IsVisible && b.Text==ClientText.Get(ClientKey.LoadingRows));
            node.Loading=false; window.UpdateLayout();
            Assert.True(child.IsVisible); Assert.False(fin.IsVisible);
            Assert.InRange(position.Y,child.TranslatePoint(new Point(),folder).Y,child.TranslatePoint(new Point(0,child.ActualHeight),folder).Y);
        } finally {window.Close();}
    });

    /// <summary>An empty list never looks empty while it is still read.</summary>
    [Fact]
    public void An_empty_list_displays_loading_then_its_placeholder_then_real_rows() => wpf.Run(app =>
    {
        var list=new ListBox {Style=(Style)app.FindResource("ListRows"),Tag=true};
        var window=new Window {Content=list,ShowInTaskbar=false,ShowActivated=false};
        try { window.Show(); System.Windows.Automation.AutomationProperties.SetHelpText(list,"No pairs"); window.UpdateLayout();
        Assert.Empty(FindVisualChildren<ProgressBar>(list));
        var fin=Assert.Single(FindVisualChildren<Image>(list)); Assert.NotNull(fin.Source); Assert.True(fin.HasAnimatedProperties);
        Assert.Equal(16,fin.Width);
        Assert.Contains(FindVisualChildren<TextBlock>(list),b=>b.Text==ClientText.Get(ClientKey.LoadingRows));
        list.Tag=false; XamlSmokeTests.Layout(list); Assert.Empty(FindVisualChildren<Image>(list));
        Assert.Contains(FindVisualChildren<TextBlock>(list),b=>b.Text=="No pairs");
        list.Items.Add("Pair A"); window.UpdateLayout(); Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(0));
        } finally { window.Close(); }
    });
}
