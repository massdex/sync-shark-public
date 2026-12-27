namespace SyncShark.Dropbox;

/// <summary>The Windows Dropbox authorizer: opens the browser, verifies its loopback return and
/// exchanges the code.</summary>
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
            () => (openBrowser ?? LoopbackReturn.StartBrowser)(SignIn.BuildAuthorizationUri(SignIn.ClientId,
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

    /// <summary>The fixed receipt or unverified-response page, with no callback values.</summary>
    public static string AcknowledgementPage(bool received) => LoopbackReturn.AcknowledgementPage(received);

    /// <summary>Receives the verified authorization code on the fixed callback.</summary>
    public static async Task<string> ReceiveCallbackAsync(Uri redirectUri, string expectedPath,
        string expectedState, CancellationToken ct, Action? browser = null) =>
        (await LoopbackReturn.ReceiveAsync(redirectUri, expectedPath, expectedState, ct,
            browser == null ? null : _ => browser())).Code;
}
