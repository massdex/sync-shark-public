using System.Text.Json;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>Reads one file's preview from the host for every client: the bytes of a PDF, the address of a video, or the host's refusal.</summary>
public static class PreviewRead
{
    /// <summary>
    /// Sends <paramref name="request"/> through <paramref name="send"/>, the client's way to send it. Exactly one part of the answer is set:
    /// <c>Pdf</c>, the stream from <paramref name="cache"/> with the whole file in it, standing at its end; <c>Video</c>, an https address;
    /// or <c>Refused</c>, the host's reply without a preview, for the client to word.
    /// </summary>
    /// <remarks>
    /// <paramref name="cache"/> opens an empty stream that can be written, read and moved in, and that deletes its own file when it closes.
    /// It is called at the first bytes, so at most once and never for a video. A returned <c>Pdf</c> belongs to the caller, who closes it;
    /// in every other case the stream is closed here.
    /// </remarks>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled before the host's reply arrived.</exception>
    /// <exception cref="InvalidDataException">The reply is no preview: an unknown kind, a PDF without bytes, or an address that is not https.</exception>
    public static async Task<(Stream? Pdf, Uri? Video, ApiResult? Refused)> Read(
        Func<ItemPreview, Func<JsonElement, Task>, CancellationToken, Task<ApiResult>> send, ItemPreview request, Func<Stream> cache, CancellationToken ct)
    {
        Stream? file = null;
        try
        {
            var reply = await send(request, async frame =>
            {
                if (ct.IsCancellationRequested) return; // Bytes that arrive after the end must not open another stream.
                file ??= cache();
                await file.WriteAsync((frame.Deserialize<PreviewChunk>(ApiExchange.Reply) ?? throw NoPreview()).Bytes, ct);
            }, ct);
            ct.ThrowIfCancellationRequested();
            if (!reply.IsOk() || ApiExchange.Optional<PreviewResult>(reply) is not { } result) return (null, null, reply);
            if (result.Kind == PreviewResult.Pdf && file is { } pdf)
            {
                file = null;
                return (pdf, null, null);
            }
            if (result.Kind == PreviewResult.Video && Uri.TryCreate(result.Url, UriKind.Absolute, out var video) && video.Scheme == Uri.UriSchemeHttps) return (null, video, null);
            throw NoPreview();
        }
        finally
        {
            file?.Dispose();
        }

        static InvalidDataException NoPreview() => new(Text.Get(TextKey.RequestFailed));
    }
}
