using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Android.Graphics;
using Android.Graphics.Pdf;
using Android.OS;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;
using Call = System.Func<string,object,System.Threading.CancellationToken,System.Func<System.Text.Json.JsonElement,System.Threading.Tasks.Task>?,System.Threading.Tasks.Task<SyncShark.Cli.Shared.Api.ApiResult>>;
using Path = System.IO.Path;
using Target = SyncShark.Android.Screens.FilesRows.Target;

namespace SyncShark.Android.Screens;

/// <summary>Shows one file of an account in a sheet: the first page of a document, a video, or why neither can be shown, with Retry.</summary>
internal sealed class FilePreviewSheet
{
    private readonly ScreenActivity ui;
    private readonly LinearLayout body;
    private readonly LinearLayout actions;
    private readonly TextView line;
    private readonly ImageView page;
    private readonly VideoView video;
    private readonly CancellationTokenSource stop = new();
    private readonly Action read;
    // The answer of the video that opens now: null once it plays, otherwise the codes Android gives for its failure.
    private TaskCompletionSource<string?> opened = null!; // Play sets it before the video can answer.

    private FilePreviewSheet(ScreenActivity ui, Call call, ItemPreview request, string name)
    {
        this.ui = ui;
        read = () => ui.Run(() => Read(call, request), stop.Token);
        var sheet = DetailSheet.Create(ui, ClientText.Get(ClientKey.FilesFile), out body, out actions);
        ui.Label(name, body);
        LayoutInflater.From(sheet.Context)!.Inflate(Resource.Layout.file_preview_sheet, body);
        line = body.FindViewById<TextView>(Resource.Id.preview_line)!;
        page = body.FindViewById<ImageView>(Resource.Id.preview_page)!;
        page.ContentDescription = name;
        video = body.FindViewById<VideoView>(Resource.Id.preview_video)!;
        video.Prepared += (_, _) => opened.TrySetResult(null);
        video.Error += (_, e) =>
        {
            e.Handled = true; // Otherwise Android shows a box of its own.
            Fault(e.What + LogLine.FactSeparator + e.Extra);
        };
        // The sound of a file can play although its pictures cannot.
        video.Info += (_, e) =>
        {
            if (e.What == global::Android.Media.MediaInfo.VideoNotPlaying) Fault(e.What + LogLine.FactSeparator + e.Extra);
        };
        // Android does not close the sheet of an activity that ends, as it does when the phone is turned.
        var turned = ui.Token.Register(() => sheet.Dismiss());
        sheet.DismissEvent += (_, _) =>
        {
            turned.Dispose();
            stop.Cancel();
            video.StopPlayback();
        };
        sheet.Show();

        void Fault(string codes)
        {
            if (!opened.TrySetResult(codes)) Refuse(ApiResult.Failed, InlineFolderLoad.General, codes);
        }
    }

    /// <summary>Opens the sheet for <paramref name="target"/> and reads its preview through <paramref name="call"/>. Closing the sheet, or the end of the activity, stops the read.</summary>
    internal static void Show(ScreenActivity ui, Call call, string account, Target target) =>
        new FilePreviewSheet(ui, call, new ItemPreview(account, target.Path), target.Item.Name).read();

    // The log gets neither the file's name nor its address, so a refusal is logged without the host's technical reason, which can hold a path.
    private async Task Read(Call call, ItemPreview request)
    {
        LogFiles.Start(nameof(ItemPreview));
        line.Text = null;
        actions.RemoveAllViews();
        var reading = InlineFolderLoad.Loading(ui);
        body.AddView(reading);
        try
        {
            var (pdf, address, refused) = await PreviewRead.Read((input, output, token) => call(ScreenHost.Method(nameof(ItemPreview)), input, token, output), request, Cache, stop.Token);
            using var file = pdf;
            stop.Token.ThrowIfCancellationRequested(); // The sheet can close between the reader's answer and this line.
            if (refused != null)
            {
                Refuse(refused.Status, ScreenHost.Failure(refused), refused.Refusal?.ToString() ?? "");
                return;
            }
            if (address != null)
            {
                if (await Play(address) is { } fault)
                {
                    Refuse(ApiResult.Failed, InlineFolderLoad.General, fault);
                    return;
                }
            }
            else
            {
                var screen = ui.Resources!.DisplayMetrics!;
                var (first, count) = await Task.Run(() => FirstPage((FileStream)pdf!, screen.WidthPixels, screen.HeightPixels));
                stop.Token.ThrowIfCancellationRequested();
                page.SetImageBitmap(first);
                page.Visibility = ViewStates.Visible;
                line.Text = ClientText.Format(ClientKey.FilesPageCount, count);
            }
            LogFiles.Result(nameof(ItemPreview), ApiResult.Ok);
        }
        catch (Exception) when (stop.IsCancellationRequested) { LogFiles.Result(nameof(ItemPreview), LogLine.Stopped); }
        catch (Exception e) when (e is not OutOfMemoryException) { Fail(LogFiles.Report(nameof(ItemPreview), e)); }
        finally { body.RemoveView(reading); }
    }

    private FileStream Cache() => new(Path.Combine(ui.CacheDir!.AbsolutePath, Guid.NewGuid().ToString("N")), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read,
        bufferSize: 0, FileOptions.Asynchronous | FileOptions.DeleteOnClose);

    // The bitmap takes the page's shape inside the screen, so its memory is bounded by the screen, however long the page is.
    private static (Bitmap Page, int Count) FirstPage(FileStream pdf, int width, int height)
    {
        pdf.Position = 0; // The reader leaves the stream at its end.
        var file = ParcelFileDescriptor.FromFd(pdf.SafeFileHandle.DangerousGetHandle().ToInt32())!;
        try
        {
            var renderer = new PdfRenderer(file);
            try
            {
                var page = renderer.OpenPage(0)!;
                try
                {
                    var scale = Math.Min((double)width / page.Width, (double)height / page.Height);
                    var drawn = Bitmap.CreateBitmap(Math.Max(1, (int)(page.Width * scale)), Math.Max(1, (int)(page.Height * scale)), Bitmap.Config.Argb8888!)!;
                    drawn.EraseColor(Color.White.ToArgb()); // Android draws only what the page holds, not the paper.
                    page.Render(drawn, null, null, PdfRenderMode.ForDisplay);
                    return (drawn, renderer.PageCount);
                }
                finally { page.Close(); }
            }
            finally { renderer.Close(); }
        }
        finally { file.Close(); }
    }

    // Null once the video plays; otherwise the codes Android gives for its failure. A later failure takes the video away again.
    private async Task<string?> Play(Uri address)
    {
        opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        video.Visibility = ViewStates.Visible;
        video.SetVideoURI(global::Android.Net.Uri.Parse(address.AbsoluteUri));
        video.Start();
        if (await opened.Task.WaitAsync(stop.Token) is { } fault) return fault;

        // The view knows the video's shape now and measures itself in it, inside the sheet's width and the screen's height.
        video.Measure(View.MeasureSpec.MakeMeasureSpec(body.Width, MeasureSpecMode.AtMost), View.MeasureSpec.MakeMeasureSpec(ui.Resources!.DisplayMetrics!.HeightPixels, MeasureSpecMode.AtMost));
        var place = video.LayoutParameters!;
        (place.Width, place.Height) = (video.MeasuredWidth, video.MeasuredHeight);
        video.LayoutParameters = place;

        var button = DetailSheet.Styled(ui, ClientText.Get(ClientKey.FilesPlayPause), Resource.Attribute.materialButtonStyle);
        button.Click += (_, _) =>
        {
            if (video.IsPlaying) video.Pause();
            else video.Start();
        };
        var seek = new SeekBar(ui) { Max = video.Duration, ContentDescription = ClientText.Get(ClientKey.FilesSeek) };
        seek.ProgressChanged += (_, e) =>
        {
            if (e.FromUser) video.SeekTo(e.Progress);
        };
        actions.AddView(button);
        actions.AddView(seek, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1));
        return null;
    }

    private void Refuse(string status, string said, string detail)
    {
        Fail(said);
        LogFiles.Result(nameof(ItemPreview), status, detail: detail);
    }

    private void Fail(string said)
    {
        video.StopPlayback();
        video.Visibility = ViewStates.Gone;
        line.Text = said;
        actions.RemoveAllViews();
        var again = DetailSheet.Styled(ui, ClientText.Get(ClientKey.Retry), Resource.Attribute.materialButtonStyle);
        again.Click += (_, _) => read();
        actions.AddView(again);
    }
}
