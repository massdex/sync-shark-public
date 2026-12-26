using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace SyncShark.Dropbox;

/// <summary>The Windows Dropbox authorizer: opens the browser, verifies its loopback return and
/// exchanges the code.</summary>
// One type and its page: every answer to the browser is written while its one return is being verified.
public sealed class SignInCallback(Action<Uri>? openBrowser = null) : SignIn.IAuthorizer
{
    /// <summary>Opens the browser, receives its verified return and exchanges the code for the
    /// grant.</summary>
    public async Task<(
        string AccessToken, string? RefreshToken, DateTime ExpiresUtc, string? AccountId,
        IReadOnlyList<string> Scopes)>
        AuthorizeAsync(DropboxApi api, CancellationToken ct)
    {
        var redirect = SignIn.RedirectUri;
        var (verifier, challenge, state) = SignIn.CreatePkceFlow();
        var code = await ReceiveCallbackAsync(redirect, redirect.AbsolutePath, state, ct,
            () => (openBrowser ?? StartBrowser)(SignIn.BuildAuthorizationUri(SignIn.ClientId,
                redirect, challenge, state)));
        // The verified return ends the person's step; the exchange is the app's own work and runs
        // under the attempt's bound.
        SignInAttempt.PersonReturned(ct);
        var token = await SignInTokens.TokenAsync(api.SendAsync, new Dictionary<string, string>
        {
            ["code"] = code,
            ["grant_type"] = "authorization_code",
            ["client_id"] = SignIn.ClientId,
            ["redirect_uri"] = redirect.AbsoluteUri,
            ["code_verifier"] = verifier
        }, connectionId: null, ct);
        return (token.AccessToken, token.RefreshToken,
            api.Clock.GetUtcNow().UtcDateTime + token.Lifetime, token.AccountId, token.Scopes);
    }

    private static void StartBrowser(Uri uri)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
    }
    // System.Uri(string) rejects longer absolute URIs on .NET 8 (Microsoft Learn, System.Uri
    // constructors).
    private const int MaximumUriCharacters = 65519;

    // The authorization code of a verified loopback return. A wrong path or state, or an absent
    // code, refuses; a verified denial returns null.
    private static string? ParseCallbackTarget(Uri uri, string expectedPath, string expectedState)
    {
        if (!uri.AbsolutePath.Equals(expectedPath, StringComparison.Ordinal))
            throw new InvalidDataException(Text.Get(TextKey.SignInReturnRetry));
        var query = ParseQuery(uri.Query);
        if (!query.TryGetValue("state", out var state) ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state),
                Encoding.UTF8.GetBytes(expectedState)))
            throw new InvalidDataException(Text.Get(TextKey.SignInReturnRetry));
        if (query.ContainsKey("error"))
            return null;
        if (!query.TryGetValue("code", out var code) || string.IsNullOrWhiteSpace(code))
            throw new InvalidDataException(Text.Get(TextKey.SignInReturnRetry));
        return code;
    }

    private static readonly Lazy<(string Html, string StyleHash)> PageTemplate = new(() =>
    {
        var resource = typeof(SignInCallback).FullName!;
        using var stream = typeof(SignInCallback).Assembly.GetManifestResourceStream(
            resource) ?? throw new InvalidDataException(resource);
        using var reader = new StreamReader(stream);
        var html = reader.ReadToEnd().ReplaceLineEndings("\n");
        var style = System.Text.RegularExpressions.Regex.Match(html, @"(?<=<style>).*?(?=</style>)",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        if (!style.Success)
            throw new InvalidDataException(resource);
        return (html, Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(style.Value))));
    });

    /// <summary>The fixed receipt or unverified-response page, with no callback values.</summary>
    public static string AcknowledgementPage(bool received) => received
        ? Page(TextKey.SignInReceivedHeading, TextKey.SignInReturnReceived)
        : Page(TextKey.SignInInvalidHeading, TextKey.SignInReturnInvalid);

    private static string Page(TextKey heading, TextKey message) =>
        TextTemplate.Fill(PageTemplate.Value.Html,
        [(nameof(BrandMark.FinPath), WebUtility.HtmlEncode(BrandMark.FinPath)),
         (nameof(BrandMark.WavePath), WebUtility.HtmlEncode(BrandMark.WavePath)),
         (nameof(TextArg.Name), WebUtility.HtmlEncode(Text.Get(TextKey.ProductName))),
         (nameof(TextArg.Label), WebUtility.HtmlEncode(Text.Get(heading))),
         (nameof(TextArg.Message), WebUtility.HtmlEncode(Text.Get(message)))]);

    /// <summary>Receives one loopback return on the fixed callback: starts listening, optionally
    /// opens the browser, verifies the return and serves the receipt page. A malformed, incomplete
    /// or unverified request serves the retry page when the socket is still writable, and the wait
    /// continues. The supplied token ends the wait.</summary>
    // One function: the listener, the pending accept and the handlers end together, whoever wins.
    public static async Task<string> ReceiveCallbackAsync(Uri redirectUri, string expectedPath,
        string expectedState,
        CancellationToken ct, Action? browser = null)
    {
        var listener = StartListener(redirectUri, expectedPath);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = lifetime.Token;
        var handlers = new List<Task<string?>>();
        var accept = AcceptAsync(listener, token);
        try
        {
            browser?.Invoke();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var next = await Task.WhenAny(handlers.Cast<Task>().Append(accept));
                if (next == accept)
                {
                    handlers.Add(HandleAsync(await accept, expectedPath, expectedState, token));
                    accept = AcceptAsync(listener, token);
                    continue;
                }
                var handled = (Task<string?>)next;
                handlers.Remove(handled);
                if (await handled is { } code)
                    return code;
            }
        }
        finally
        {
            lifetime.Cancel();
            listener.Stop();
            // An accept can finish at the same time as the winning callback, before its client has
            // a handler.
            await ((Task)accept).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (accept.IsCompletedSuccessfully)
                accept.Result.Dispose();
            await ((Task)Task.WhenAll(handlers)).ConfigureAwait(
                ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    // One function: each way a return can fail sends its page before the client is closed.
    private static async Task<string?> HandleAsync(TcpClient client, string path, string state,
        CancellationToken ct)
    {
        using var owned = client;
        await using var stream = client.GetStream();
        Uri target;
        try
        {
            var requestTarget = await ReadCallbackTargetAsync(stream, ct);
            target = new Uri(SignIn.RedirectUri.GetLeftPart(UriPartial.Authority) + requestTarget);
        }
        catch (Exception error) when (error is IOException or InvalidDataException
            or UriFormatException or SocketException)
        {
            await TryWriteRetryAsync(stream, ct);
            return null;
        }
        string? code;
        try
        {
            code = ParseCallbackTarget(target, path, state);
        }
        catch (InvalidDataException)
        {
            // A return this attempt cannot verify, such as a replaced attempt's tab, gets the retry
            // page and never settles it.
            await TryWriteRetryAsync(stream, ct);
            return null;
        }
        catch
        {
            await TryWriteRetryAsync(stream, ct);
            throw;
        }
        if (code == null)
        {
            await TryWriteRetryAsync(stream, ct, notApproved: true);
            throw new InvalidOperationException(Text.Get(TextKey.SignInReturnRetry));
        }
        await WritePageAsync(stream, AcknowledgementPage(received: true), ct);
        return code;
    }

    private static async Task<TcpClient> AcceptAsync(TcpListener listener, CancellationToken ct)
    {
        try
        {
            return await listener.AcceptTcpClientAsync(ct);
        }
        catch (SocketException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
    }

    private static TcpListener StartListener(Uri redirectUri, string expectedPath)
    {
        ArgumentNullException.ThrowIfNull(redirectUri, nameof(redirectUri));
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedPath, nameof(expectedPath));
        var listener = new TcpListener(IPAddress.Loopback, redirectUri.Port);
        try
        {
            listener.Start();
        }
        catch (SocketException error)
        {
            throw new InvalidOperationException(Text.Get(TextKey.SignInReturnRetry), error);
        }
        return listener;
    }

    // One function: one scan over one buffer finds the request line and the end of the headers.
    private static async Task<string> ReadCallbackTargetAsync(Stream stream, CancellationToken ct)
    {
        // The ASCII target is joined to this origin before Uri parses it; include the GET framing
        // and CRLF.
        var maxTarget = MaximumUriCharacters - SignIn.RedirectUri.GetLeftPart(
            UriPartial.Authority).Length;
        var buffer = new byte[maxTarget
            + $"{HttpMethod.Get}  {Routes.LoopbackHttpVersion}\r\n".Length];
        var offset = 0;
        var readingLine = true;
        string? target = null;
        uint tail = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), ct);
            if (read == 0)
                throw new InvalidDataException(Text.Get(TextKey.SignInReturnRetry));
            for (var i = offset; i < offset + read; i++)
            {
                // RFC 9112 section 2.1: the empty line ends the headers, even across reads.
                tail = (tail << 8) | buffer[i];
                if (readingLine && (ushort)tail == 0x0D0A)
                {
                    readingLine = false;
                    var parts = Encoding.ASCII.GetString(buffer, 0, i - 1).Split(' ');
                    // RFC 9112 §3: method SP request-target SP HTTP-version.
                    if (parts is [var method, var requestTarget, var version]
                        && method == HttpMethod.Get.Method && version == Routes.LoopbackHttpVersion)
                        target = requestTarget;
                }
                if (tail == 0x0D0A0D0A)
                    return target ?? throw new InvalidDataException(
                        Text.Get(TextKey.SignInReturnRetry));
            }
            offset += read;
            // Drain even a rejected request before sending its retry page; never retain the header
            // block.
            if (offset == buffer.Length)
                readingLine = false;
            if (!readingLine)
                offset = 0;
        }
    }

    // Best effort for a return that cannot be verified, bounded by the same attempt token; a closed
    // socket or a cancelled attempt simply ends it without waiting.
    private static async Task TryWriteRetryAsync(Stream stream, CancellationToken ct,
        bool notApproved = false)
    {
        if (ct.IsCancellationRequested)
            return;
        try
        {
            var html = notApproved ? Page(TextKey.SignInDeniedHeading,
                TextKey.SignInReturnDenied) : AcknowledgementPage(received: false);
            await WritePageAsync(stream, html, ct);
        }
        catch (Exception error) when (error is IOException or SocketException
            or ObjectDisposedException or OperationCanceledException) { }
    }

    private static async Task WritePageAsync(Stream stream, string html, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(html);
        var header = Encoding.ASCII.GetBytes(TextTemplate.Fill(Routes.LoopbackResponseHead,
            [(nameof(Routes.LoopbackHttpVersion), Routes.LoopbackHttpVersion),
             (nameof(PageTemplate.Value.StyleHash), PageTemplate.Value.StyleHash),
             (nameof(bytes.Length), bytes.Length.ToString(CultureInfo.InvariantCulture))]));
        await stream.WriteAsync(header, ct);
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            // WHATWG URL §5.1: only the first equals separates name from value.
            var separator = part.IndexOf('=');
            var name = separator < 0 ? part : part[..separator];
            var value = separator < 0 ? string.Empty : part[(separator + 1)..];
            result[Uri.UnescapeDataString(name.Replace('+', ' '))] =
                Uri.UnescapeDataString(value.Replace('+', ' '));
        }
        return result;
    }
}
