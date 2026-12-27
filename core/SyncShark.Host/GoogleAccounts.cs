#if WINDOWS
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Dropbox;
using SyncShark.Google;

namespace SyncShark.Host;

internal sealed class GoogleAccounts(HttpClient? http = null, Action<Uri>? browser = null)
{
    private readonly DriveApi drive = new(http);
    internal static bool Current(Commands owner, IEnumerable<KeyValuePair<string, long?>> stamps) {
        var members = owner.Connections.ReadAccounts(owner.ProductRoot);
        return stamps.All(a => members.ContainsKey(a.Key) && owner.Credentials.ObserveGoogle(a.Key)?.Stamp == a.Value);
    }
    internal static readonly ApiResult Stale = new(ApiResult.Stale, Refusal: TextKey.AccountChangeStale);

    internal async Task<ApiResult> Connect(Commands owner, Host host, string? file, string? account, CancellationToken ct) {
        if (account != null && !owner.Connections.ReadAccounts(owner.ProductRoot).ContainsKey(account)) return new(ApiResult.Invalid);
        var observed = account == null ? null : owner.Credentials.ObserveGoogle(account);
        try {
            var grant = await SignInAttempt.RunAuthorizationAttemptAsync(ct, SignInAttempt.AuthorizationBound,
                token => new GoogleSignIn(drive).AuthorizeAsync(file, observed?.Value, browser ?? LoopbackReturn.StartBrowser, token),
                (finish, token) => finish(token));
            var id = Connections.CreateGoogleId(grant.Sub);
            if (account != null && account != id) return new(ApiResult.Refused, Refusal: TextKey.GoogleAccountMismatch);
            return await host.Mutate(() => {
                if (account != null && !Current(owner, [new(id, observed?.Stamp)])) return Task.FromResult(Stale);
                ct.ThrowIfCancellationRequested();
                owner.Credentials.SaveGoogle(id, grant.Bundle);
                return Task.FromResult(Publish(owner, id, grant.Label));
            }, ct);
        } catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException)) {
            var key = e switch {
                SignInFailedException { Cause: TextKey.SignInTimedOut } => TextKey.GoogleSignInTimedOut,
                SignInFailedException => TextKey.GoogleSignInCancelled,
                _ => HostDispatch.Sentence(e) ?? TextKey.GoogleSignInFailed };
            var status = key switch {
                TextKey.GoogleClientInvalid => ApiResult.Invalid,
                TextKey.GoogleAccessRefused or TextKey.FolderUnavailable => ApiResult.Refused,
                _ => e is IOException && e.Message == Text.Get(TextKey.GoogleSignInFailed) ? ApiResult.Unknown : ApiResult.Failed };
            return Commands.Failed(status, null, RunLog.FailureTag(e), key);
        }
    }

    internal static ApiResult Publish(Commands owner, string id, string? label) {
        var root = owner.ProductRoot; var account = new AccountId(id);
        var observed = label == null ? owner.Credentials.ObserveGoogle(id) : null;
        try {
            owner.Connections.SetConnected(owner.ProductRoot, ref root, id, label != null, label);
            if (observed is {} entry) owner.Credentials.RemoveGoogleObserved(id, entry);
            return new(ApiResult.Ok, account);
        } catch (Exception e) when (e is not OutOfMemoryException) {
            return Commands.Failed(ApiResult.Partial, account, RunLog.FailureTag(e), TextKey.AccountChangeStale);
        }
    }

    private async Task<string> Open(string id, string? bundle, CancellationToken ct) {
        try {
            var (sub, access) = await new GoogleSignIn(drive).OpenAsync(bundle ?? throw new InvalidDataException(Text.Get(TextKey.GoogleConnectAgain)), ct);
            if (Connections.CreateGoogleId(sub) != id) throw new InvalidDataException(Text.Get(TextKey.GoogleAccountMismatch));
            return access;
        } catch (InvalidOperationException) { throw new RemoteReadStoppedException(TextKey.GoogleConnectAgain, Text.Get(TextKey.GoogleConnectAgain)); }
    }

    internal async Task<AccountInfo> Facts(Commands owner, string id, string? name, Dictionary<string, long?> stamps, CancellationToken ct) {
        try {
            var entry = owner.Credentials.ObserveGoogle(id);
            stamps.Add(id, entry?.Stamp);
            var facts = await drive.AccountAsync(await Open(id, entry?.Value, ct), ct);
            return new(id, facts.Label, facts.Used, facts.Limit, Provider: Connections.GoogleService, Verified: true);
        } catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
            new Host.DiagnosticLog().Line(RunLog.FailureTag(e));
            return new(id, name, Provider: Connections.GoogleService, Verified: e is RemoteReadStoppedException or InvalidDataException ? false : null);
        }
    }

    internal async Task<ApiResult> Folders(Commands owner, string id, string parent, Func<object?,Task> send, CancellationToken ct) {
        if (!owner.Connections.ReadAccounts(owner.ProductRoot).ContainsKey(id)) return Stale;
        var entry = owner.Credentials.ObserveGoogle(id);
        void Check() {
            ct.ThrowIfCancellationRequested();
            if (!Current(owner, [new(id, entry?.Stamp)])) throw new InvalidOperationException(Text.Get(TextKey.AccountChangeStale));
        }
        var page = new FolderChildPage(true, rows => { Check(); return send(rows); });
        try {
            var resolved = await drive.FoldersAsync(await Open(id, entry?.Value, ct), parent, async (child, name) => {
                var row = new FolderChild(name, true, Id: child);
                if (ApiWire.Frame(PipeFrame.Output, new[] { row }).Length - sizeof(byte) > PipeFrame.MaximumPayload) throw new OverflowException();
                await page.Add(row);
            }, ct);
            await page.Flush(); Check();
            return new(ApiResult.Ok, new FolderCursor(null, null, resolved));
        } catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
            var key = HostDispatch.Sentence(e);
            if (key == TextKey.AccountChangeStale) return Stale;
            if (page.Emitted || e is InventoryIncompleteException) return new(ApiResult.Partial, Reason: RunLog.FailureTag(e), Refusal: TextKey.FolderListIncomplete);
            var status = e switch { OverflowException => ApiResult.Unrepresentable, ArgumentException => ApiResult.Invalid,
                InvalidDataException when key != TextKey.GoogleConnectAgain => ApiResult.Refused, _ => ApiResult.Failed };
            return new(status, Reason: RunLog.FailureTag(e), Refusal: key ?? TextKey.GoogleUnavailable);
        }
    }
}
#endif
