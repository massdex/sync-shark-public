using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Files;

/// <summary>Reads one file's preview: a PDF, the address of a video, or why neither can be shown.</summary>
public sealed class FileMedia : ViewModelBase
{
    private readonly IStructuredHost host;
    private CancellationTokenSource? reading;

    internal FileMedia(IStructuredHost host) => this.host = host;

    /// <summary>The selected PDF in a temporary file that is deleted when the preview closes.</summary>
    public Stream? Pdf { get; private set; }

    /// <summary>Playback URI for the selected video.</summary>
    public Uri? Video { get; private set; }

    internal void Clear()
    {
        reading?.Cancel();
        reading = null;
        ErrorMessage = null;
        Pdf?.Dispose();
        Pdf = null;
        Video = null;
        Changed();
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(Pdf));
        OnPropertyChanged(nameof(Video));
    }

    /// <summary>Reads the preview of one file; a failure is shown by <see cref="ViewModelBase.ErrorMessage"/>.</summary>
    internal async Task Load(string account, string path)
    {
        Clear();
        using var stop = new CancellationTokenSource();
        reading = stop;
        try
        {
            var (pdf, video, refused) = await PreviewRead.Read((request, output, ct) => host.StreamAsync(HostMethods.For<ItemPreview>(), request, output, ct),
                new ItemPreview(account, path),
                () => new FileStream(Path.GetTempFileName(), new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.ReadWrite, Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose }),
                stop.Token);
            if (stop.IsCancellationRequested)
            {
                pdf?.Dispose(); // The dispatcher can run Clear between the reader's answer and this line.
                return;
            }
            if (refused != null)
            {
                ErrorMessage = HostOutcomeText.Display(refused);
                return;
            }
            Pdf = pdf;
            Video = video;
            Changed();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!stop.IsCancellationRequested) ErrorMessage = Report(ex);
        }
        finally
        {
            if (reading == stop) reading = null;
        }
    }
}
