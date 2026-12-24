using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using SyncShark.Core.Contracts;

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
        FileStream? file = null;
        try
        {
            var reply = await host.StreamAsync(HostMethods.For<ItemPreview>(), new ItemPreview(account, path), async frame =>
            {
                if (stop.IsCancellationRequested) return;
                file ??= new(Path.GetTempFileName(), new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.ReadWrite, Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose });
                await file.WriteAsync((frame.Deserialize<PreviewChunk>(ApiExchange.Reply) ?? throw new InvalidDataException(global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed))).Bytes, stop.Token);
            }, stop.Token);
            if (stop.IsCancellationRequested) return;
            if (!reply.IsOk() || HostOutcomeText.Data<PreviewResult>(reply) is not { } result)
            {
                ErrorMessage = HostOutcomeText.Display(reply);
                return;
            }
            if (result.Kind == PreviewResult.Pdf && file != null)
            {
                Pdf = file;
                file = null;
            }
            else if (result.Kind == PreviewResult.Video && Uri.TryCreate(result.Url, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps) Video = url;
            else throw new InvalidDataException(global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed));
            Changed();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!stop.IsCancellationRequested) ErrorMessage = Report(ex);
        }
        finally
        {
            file?.Dispose();
            if (reading == stop) reading = null;
        }
    }
}
