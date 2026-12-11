using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>Builds requests from the embedded catalog without following redirects.</summary>
public static class DropboxHttp
{
    // Dropbox adds up to 90 seconds of jitter to the requested longpoll timeout.
    internal const int LongpollMaxSeconds = 30;
    private const int LongpollClientAllowanceSeconds = 90;
    private static readonly TimeSpan LongpollAllowance = TimeSpan.FromSeconds(LongpollMaxSeconds + LongpollClientAllowanceSeconds);
    public static HttpClient CreateClient(EngineSettings settings) => new(new SocketsHttpHandler {
        AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        ConnectTimeout = TimeSpan.FromSeconds(settings.DropboxConnectAllowanceSeconds),
        PlaintextStreamFilter = (context, _) => ValueTask.FromResult<Stream>(new ProviderActivityStream(context.PlaintextStream,
            context.InitialRequestMessage.RequestUri?.Host == Routes.Endpoint(DropboxProtocol.ListFolderLongpoll).Host
                ? LongpollAllowance : ResponseStream.OrdinaryAllowance, ResponseStream.OrdinaryAllowance, settings.Clock)) }) { Timeout = Timeout.InfiniteTimeSpan };

    internal static HttpRequestMessage Request(string route, string argument, HttpContent? upload)
    {
        var style = Routes.StyleOf(route);
        if (Routes.PolicyOf(route) == Routes.Policy.Denied || (style == Routes.Style.Upload) != (upload != null))
            throw new ArgumentException(nameof(route));
        var request = new HttpRequestMessage(HttpMethod.Post, Routes.Endpoint(route));
        if (style == Routes.Style.Rpc)
            request.Content = new StringContent(Routes.VoidArg(route) ? "null" : argument, Encoding.UTF8, "application/json");
        else
        {
            request.Headers.Add(DropboxProtocol.ArgHeader, Routes.ArgHeader(argument));
            if (upload != null) { upload.Headers.ContentType = new(DropboxProtocol.OctetStream); request.Content = upload; }
        }
        return request;
    }
    internal static async ValueTask BindAsync(HttpRequestMessage request, string route, string ns,
        Func<CancellationToken, ValueTask<string?>>? source, CancellationToken ct)
    {
        if (Routes.IsNoAuth(route)) return;
        if (source != null) request.Headers.Authorization = new AuthenticationHeaderValue(DropboxProtocol.BearerScheme,
            await source(ct).ConfigureAwait(false) ?? throw new InvalidDataException(Text.Get(TextKey.DropboxRefused)));
        if (ns.Length > 0 && route != DropboxProtocol.GetCurrentAccount)
            request.Headers.Add(DropboxProtocol.PathRootHeader, JsonSerializer.Serialize(new Dictionary<string,string> {
                [DropboxProtocol.Tag] = DropboxProtocol.Root, [DropboxProtocol.Root] = ns }));
    }
    internal static TimeSpan? RetryAfter(HttpResponseMessage response, TimeProvider clock) =>
        response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - (response.Headers.Date ?? clock.GetUtcNow()));
}
