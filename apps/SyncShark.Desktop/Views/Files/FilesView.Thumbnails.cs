using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Massdex.SyncShark.Desktop.ViewModels.Files;

namespace Massdex.SyncShark.Desktop.Views.Files;

public partial class FilesView
{
    private readonly Dictionary<Image, (FilesRow Row, ThumbnailSize Size)> requested = new();
    private readonly HashSet<Image> realized = [];
    private CancellationTokenSource? loading;
    private bool queued;

    private void ImageLoaded(object sender, RoutedEventArgs e)
    {
        realized.Add((Image)sender);
        QueueImages();
    }

    private void ImageUnloaded(object sender, RoutedEventArgs e)
    {
        var image = (Image)sender;
        realized.Remove(image);
        requested.Remove(image);
        image.Source = null;
    }

    private void ImageChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var image = (Image)sender;
        image.Source = null;
        requested.Remove(image);
        QueueImages();
    }

    private void CancelImages()
    {
        loading?.Cancel();
        ThumbnailFailure.Content = null;
        requested.Clear();
        foreach (var img in realized) img.Source = null;
    }

    private void QueueImages()
    {
        // After a refused answer only Retry or another folder asks again, not each scroll.
        if (queued || !IsLoaded || attached?.Visible != true || ThumbnailFailure.Content != null) return;
        queued = true;
        if (loading != null) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(async () =>
        {
            queued = false;
            await LoadImages();
        }));
    }

    // One function: one cancellable batch keeps each shown image with the row it was asked for, checks both again when the answer comes, and starts what was queued meanwhile.
    private async Task LoadImages()
    {
        if (loading != null || attached?.Visible != true || !IsLoaded || Model.All) return;
        using var stop = new CancellationTokenSource();
        loading = stop;
        try
        {
            var size = Model.Grid ? ThumbnailSize.Grid : ThumbnailSize.List;
            var pending = realized
                .Where(i => i.IsVisible && i.DataContext is FilesRow r && r.Item.Thumbnail
                    && (!requested.TryGetValue(i, out var old) || old != (r, size)))
                .Select(i => (Image: i, Row: (FilesRow)i.DataContext)).ToArray();
            if (pending.Length > 0)
            {
                var thumbnails = await Model.Thumbnails(pending.Select(x => x.Row.Path).ToArray(), size, stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                // Each image is matched by the path the host echoes, and one that cannot be decoded keeps its type glyph without stopping the rest.
                foreach (var entry in pending)
                {
                    if (entry.Image.DataContext != entry.Row || !realized.Contains(entry.Image) || !thumbnails.TryGetValue(entry.Row.Path, out var thumbnail)) continue;
                    requested[entry.Image] = (entry.Row, size);
                    if (thumbnail.Jpeg == null) continue;
                    try
                    {
                        using var bytes = new MemoryStream(Convert.FromBase64String(thumbnail.Jpeg));
                        entry.Image.Source = Decoded(bytes);
                    }
                    catch (Exception ex) when (ex is FormatException or NotSupportedException) { }
                }
            }
            if (!stop.IsCancellationRequested) ThumbnailFailure.Content = null;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!stop.IsCancellationRequested) ThumbnailFailure.Content = Model.Report(ex);
        }
        finally
        {
            loading = null;
            if (queued)
            {
                queued = false;
                QueueImages();
            }
        }
    }
}
