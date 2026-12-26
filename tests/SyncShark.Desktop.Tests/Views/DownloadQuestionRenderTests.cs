using Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Dialogs;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The window that asks before online-only files are downloaded, for the pictures.</summary>
[Collection(nameof(WpfCollection))]
public sealed class DownloadQuestionRenderTests(WpfTestApp wpf)
{
    /// <summary>The whole question and both buttons show without scrolling, with one file and with several pairs.</summary>
    [Theory, InlineData("Light", false), InlineData("Dark", false), InlineData("Light", true), InlineData("Dark", true)]
    public void The_whole_question_shows_with_both_buttons(string theme, bool several) => wpf.Run(theme, app =>
    {
        var question = several ? DownloadQuestionTests.Several : DownloadQuestionTests.One;
        var window = new ConfirmWindow(new(ClientText.Get(ClientKey.OnlineOnlyDownloadTitle), question, ClientText.Get(ClientKey.FilesDownload), ClientText.Get(ClientKey.Cancel), false))
            { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show(); window.UpdateLayout();
            Assert.Contains(XamlSmokeTests.FindVisualChildren<TextBlock>(window), text => text.Text == question);
            Assert.Equal(0, Assert.Single(XamlSmokeTests.FindVisualChildren<ScrollViewer>(window)).ScrollableHeight);
            Assert.All(new[] { window.Footer.ConfirmButton, window.Footer.CancelButton }, button => Assert.True(button.IsVisible && button.ActualHeight > 0));
            FolderChangesRenderTests.PictureFile((FrameworkElement)window.Content, "Download-online-only-" + (several ? "several" : "one"), theme);
        }
        finally { window.Close(); }
    });
}
