using System.Windows;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;

namespace Massdex.SyncShark.Desktop.Views.Files;

public partial class FilesView
{
    private Stream? showing;
    private bool playing;

    private void ClearPreview()
    {
        showing = null;
        PdfPage.Source = null;
        PageCount.Text = string.Empty;
        Player.Close();
        Player.Source = null;
        playing = false;
        VideoPanel.Visibility = Visibility.Collapsed;
    }

    private async void RenderMedia()
    {
        if (Model.Media.Video is {} url)
        {
            if (Player.Source == url) return;
            ClearPreview();
            VideoPanel.Visibility = Visibility.Visible;
            Player.Source = url;
            Player.Play();
            playing = true;
            return;
        }
        if (Model.Media.Pdf is not {} pdf)
        {
            ClearPreview();
            return;
        }
        if (ReferenceEquals(showing, pdf)) return;
        ClearPreview();
        showing = pdf;
        pdf.Position = 0; // The reader starts where the download, or an earlier drawing, stopped.
        try
        {
            var doc = await PdfDocument.LoadFromStreamAsync(pdf.AsRandomAccessStream());
            if (!ReferenceEquals(showing, pdf)) return;
            const uint firstIndex = 0; // WinRT PdfDocument uses zero-based page indices.
            using var page = doc.GetPage(firstIndex);
            using var image = new MemoryStream();
            using var target = image.AsRandomAccessStream();
            await page.RenderToStreamAsync(target);
            if (!ReferenceEquals(showing, pdf)) return;
            image.Position = 0;
            PdfPage.Source = Decoded(image);
            PageCount.Text = ClientText.Format(ClientKey.FilesPageCount, doc.PageCount);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (ReferenceEquals(showing, pdf)) PageCount.Text = Model.Report(e);
        }
    }

    private static BitmapImage Decoded(Stream source)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = source;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private void VideoFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (attached == null || Player.Source == null) return;
        ClearPreview();
        Model.Media.ErrorMessage = Model.Report(e.ErrorException);
    }

    private void VideoOpened(object sender, RoutedEventArgs e)
    {
        if (Player.NaturalDuration.HasTimeSpan) Seek.Maximum = Player.NaturalDuration.TimeSpan.TotalSeconds;
    }

    private void PlayPause(object sender, RoutedEventArgs e)
    {
        if (playing) Player.Pause();
        else Player.Play();
        playing = !playing;
    }

    private void SeekVideo(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Player.Source != null) Player.Position = TimeSpan.FromSeconds(e.NewValue);
    }
}
