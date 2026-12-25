using System.IO;
using System.Text.Json;
using Massdex.SyncShark.Desktop.ViewModels.Files;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>The shared reader of a file's preview: what it answers, and that it closes the cache stream whenever it does not hand it over.</summary>
public sealed class PreviewReadTests
{
    private readonly List<MemoryStream> opened = [];
    private readonly CancellationTokenSource stop = new();

    // The doubles below answer at once; the limit ends a reader that waits for something else.
    private Task<(Stream? Pdf, Uri? Video, ApiResult? Refused)> Read(Func<Func<JsonElement, Task>, Task<ApiResult>> host) =>
        PreviewRead.Read((_, output, _) => host(output), new ItemPreview("account", "A.pdf"), () =>
        {
            opened.Add(new MemoryStream());
            return opened[^1];
        }, stop.Token).WaitAsync(TimeSpan.FromSeconds(10));

    private static JsonElement Bytes(params byte[] bytes) => JsonSerializer.SerializeToElement(new PreviewChunk(bytes), ApiWire.Json);

    private void OpenedOnceAndClosed() => Assert.False(Assert.Single(opened).CanRead);

    /// <summary>Notices lost, repeated or reordered bytes, a second cache stream, and a stream that is closed before the caller has it.</summary>
    [Fact]
    public async Task A_pdf_is_the_open_stream_with_every_byte_in_order()
    {
        var (pdf, video, refused) = await Read(async output =>
        {
            await output(Bytes(1, 2));
            await output(Bytes(3));
            return new(ApiResult.Ok, new PreviewResult(PreviewResult.Pdf));
        });
        Assert.Same(Assert.Single(opened), pdf);
        Assert.True(pdf!.CanRead);
        Assert.Equal(new byte[] { 1, 2, 3 }, opened[0].ToArray());
        Assert.Null(video);
        Assert.Null(refused);
    }

    /// <summary>Notices a cache file made for a video, and an address that is changed or not handed over.</summary>
    [Fact]
    public async Task A_video_is_its_address_without_a_cache_stream()
    {
        var (pdf, video, refused) = await Read(_ => Task.FromResult(new ApiResult(ApiResult.Ok, new PreviewResult(PreviewResult.Video, "https://example.com/clip"))));
        Assert.Equal(new Uri("https://example.com/clip"), video);
        Assert.Empty(opened);
        Assert.Null(pdf);
        Assert.Null(refused);
    }

    /// <summary>Notices a player that would get an address without https, an unknown kind taken for a PDF, and a stream left open by either.</summary>
    [Theory]
    [InlineData(PreviewResult.Video, "http://example.com/clip")]
    [InlineData(PreviewResult.Video, "file:///clip.mp4")]
    [InlineData(PreviewResult.Video, "clip.mp4")]
    [InlineData(PreviewResult.Video, null)]
    [InlineData("unknown", "https://example.com/clip")]
    public async Task An_answer_that_is_no_preview_is_an_error_and_closes_the_stream(string kind, string? url)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Read(async output =>
        {
            await output(Bytes(1));
            return new(ApiResult.Ok, new PreviewResult(kind, url));
        }));
        OpenedOnceAndClosed();
    }

    /// <summary>Notices a PDF without any bytes that is handed over as if there were one.</summary>
    [Fact]
    public async Task A_pdf_without_bytes_is_an_error()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Read(_ => Task.FromResult(new ApiResult(ApiResult.Ok, new PreviewResult(PreviewResult.Pdf)))));
        Assert.Empty(opened);
    }

    /// <summary>Notices a half-read PDF shown after a refusal, a refusal whose reason is lost, and a stream left open by it.</summary>
    [Theory, InlineData(ApiResult.Failed), InlineData(ApiResult.Unknown), InlineData(ApiResult.Ok)]
    public async Task A_reply_without_a_preview_is_given_back_and_closes_the_stream(string status)
    {
        var reply = new ApiResult(status, Reason: "fixture");
        var (pdf, video, refused) = await Read(async output =>
        {
            await output(Bytes(1));
            return reply;
        });
        Assert.Same(reply, refused);
        Assert.Null(pdf);
        Assert.Null(video);
        OpenedOnceAndClosed();
    }

    /// <summary>Notices a stream left open when the connection fails in the middle, and an error that is swallowed.</summary>
    [Fact]
    public async Task A_failed_read_passes_its_error_on_and_closes_the_stream()
    {
        await Assert.ThrowsAsync<IOException>(() => Read(async output =>
        {
            await output(Bytes(1));
            throw new IOException();
        }));
        OpenedOnceAndClosed();
    }

    /// <summary>Notices a stream left open by a cancel in the middle, a finished answer that still counts after it, and late bytes that are written or open a stream.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task A_cancel_closes_the_stream_and_ignores_what_comes_after(bool started)
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Read(async output =>
        {
            if (started) await output(Bytes(1));
            stop.Cancel();
            await output(Bytes(2));
            return new(ApiResult.Ok, new PreviewResult(PreviewResult.Pdf));
        }));
        if (!started)
        {
            Assert.Empty(opened);
            return;
        }
        OpenedOnceAndClosed();
        Assert.Equal(new byte[] { 1 }, opened[0].ToArray()); // A closed MemoryStream still gives its bytes.
    }

    /// <summary>
    /// Notices a preview that appears after it was closed. The answer reaches the screen in several turns of its thread, and closing the
    /// preview can fall before each of them, also after the reader has finished.
    /// </summary>
    [Fact]
    public void A_preview_closed_before_any_turn_of_its_answer_is_not_shown()
    {
        var (video, turns) = Answer(null);
        Assert.NotNull(video);
        Assert.True(turns > 1, "The reader and the screen must each take a turn.");
        Assert.All(Enumerable.Range(0, turns), closing => Assert.Null(Answer(closing).Video));
    }

    // The address on screen after the answer, and its turns; with a number, the preview is closed before that turn.
    private static (Uri? Video, int Turns) Answer(int? closing)
    {
        var answer = new TaskCompletionSource<ApiResult>();
        var media = new FileMedia(new FilesReadTests.Source { Preview = (_, _) => answer.Task });
        var thread = new Turns();
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(thread);
        Task load;
        try { load = media.Load("account", "Clip.mp4"); }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
        answer.SetResult(new(ApiResult.Ok, new PreviewResult(PreviewResult.Video, "https://example.com/clip")));
        var turns = 0;
        for (; thread.Waiting.TryDequeue(out var next); turns++)
        {
            if (turns == closing) media.Clear();
            next.Work(next.State);
        }
        Assert.True(load.IsCompletedSuccessfully);
        Assert.Null(media.ErrorMessage);
        return (media.Video, turns);
    }

    // A thread whose turns the test takes one by one.
    private sealed class Turns : SynchronizationContext
    {
        internal Queue<(SendOrPostCallback Work, object? State)> Waiting { get; } = new();
        public override void Post(SendOrPostCallback d, object? state) => Waiting.Enqueue((d, state));
    }
}
