namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Fields of one form row have one height.</summary>
[Collection(nameof(WpfCollection))]
public sealed class FieldHeightTests(WpfTestApp wpf)
{
    /// <summary>The text box pads its text once, as the drop-down beside it does.</summary>
    [Fact]
    public void A_text_box_is_as_high_as_a_drop_down() => wpf.Run(_ =>
    {
        var text = new TextBox { Text = "Pair A", VerticalAlignment = VerticalAlignment.Top };
        var choice = new ComboBox { Items = { "Pair A" }, SelectedIndex = 0, VerticalAlignment = VerticalAlignment.Top };
        var window = new Window { Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { text, choice } }, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show(); window.UpdateLayout();
            Assert.Equal(choice.ActualHeight, text.ActualHeight);
        }
        finally { window.Close(); }
    });
}
