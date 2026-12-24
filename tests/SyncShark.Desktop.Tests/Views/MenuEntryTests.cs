namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The entries of a workspace menu.</summary>
[Collection(nameof(WpfCollection))]
public sealed class MenuEntryTests(WpfTestApp wpf)
{
    /// <summary>A disabled entry can still say why it is disabled.</summary>
    [Fact]
    public void Disabled_menu_entries_dim_and_allow_their_reason_tooltip() => wpf.Run(_ =>
    {
        var item = Massdex.SyncShark.Desktop.Presentation.WorkspaceMenuItem.Entry("Repair", "sync");
        item.ToolTip = "Host unavailable";
        XamlSmokeTests.Layout(item);
        Assert.Equal(1d, item.Opacity);
        item.IsEnabled = false;
        Assert.Equal(0.5, item.Opacity);
        Assert.True(ToolTipService.GetShowOnDisabled(item));
    });

    /// <summary>A name with an underscore is not read as a shortcut key.</summary>
    [Fact]
    public void Menu_headers_render_underscores_literally() => wpf.Run(_ =>
    {
        var item = Massdex.SyncShark.Desktop.Presentation.WorkspaceMenuItem.Entry("Client_Files", "folder");
        XamlSmokeTests.Layout(item);
        Assert.Contains(FindVisualChildren<TextBlock>(item), label => label.Text == "Client_Files");
    });
}
