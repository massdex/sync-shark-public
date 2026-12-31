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
            return await host.Mutate(async () => {
                if (account != null && !Current(owner, [new(id, observed?.Stamp)])) return Stale;
                ct.ThrowIfCancellationRequested();
                return await Change(owner, host, id, (grant.Bundle, grant.Label), ct);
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

    internal static Task<ApiResult> Disconnect(Commands owner, Host host, string id, CancellationToken ct) =>
        host.Mutate(() => Change(owner, host, id, null, ct), ct);

    // Saves a new sign-in, or none to disconnect. The account's pairs stop before that and go on with what is saved then, unless the account is gone.
    private static async Task<ApiResult> Change(Commands owner, Host host, string id, (string Bundle, string Label)? grant, CancellationToken ct) {
        IReadOnlyList<PairDef> pairs = host.Providers.DrivesFor == null ? [] : await host.List(ct);
        await host.DetachAccount(pairs, id);
        var root = owner.ProductRoot; var account = new AccountId(id);
        var gone = false;
        try {
            if (grant is {} given) owner.Credentials.SaveGoogle(id, given.Bundle);
            var observed = grant == null ? owner.Credentials.ObserveGoogle(id) : null;
            try {
                owner.Connections.SetConnected(owner.ProductRoot, ref root, id, grant != null, grant?.Label);
                gone = grant == null;
                if (observed is {} entry) owner.Credentials.RemoveGoogleObserved(id, entry);
                return new(ApiResult.Ok, account);
            } catch (Exception e) when (e is not OutOfMemoryException) {
                return Commands.Failed(ApiResult.Partial, account, RunLog.FailureTag(e), TextKey.AccountChangeStale);
            }
        } finally {
            host.Providers.Detach(id); // After the change: until then the account can still be opened as it was.
            if (!gone) foreach (var pair in pairs.Where(p => p.ConnectionId == id && !p.Rules.Paused))
                await host.LaunchOrSwitchOff(pair, () => host.Launch(pair, CancellationToken.None));
        }
    }

    internal static IContentHash NewHash() => DriveApi.NewHash();

    /// <summary>Opens a connected account for its pairs. Each gets a reader of its own folder and a writer that refuses; they share the account's transfers and its access value.</summary>
    internal Func<PairDef, (IRemoteReader Reader, IRemoteWriter Writer)> Pairs(Commands owner, Host host, string id) {
        var stamp = owner.Credentials.ObserveGoogle(id)?.Stamp;
        // A lost or replaced sign-in stops the pair; it never reads as an empty Drive.
        void Check() { if (!Current(owner, [new(id, stamp)])) throw Lost(); }
        static RemoteReadStoppedException Lost() => new(TextKey.GoogleReconnect, Text.Get(TextKey.GoogleReconnect));
        Check();
        SemaphoreSlim gate = new(1);
        (string? Value, long Asked, TimeSpan Lasts) kept = default;
        return drive.Bind(id, Access, host.Settings, TextKey.FailDriveReadOnly, (pair, ids, keys, ct) =>
            host.Store?.Observed.RemoteRowsAsync(pair, ids, keys, ct) ?? Task.FromResult<IReadOnlyList<ItemRow>>([]));

        async Task<string> Access(CancellationToken ct) {
            await gate.WaitAsync(ct);
            try {
                // Measured by elapsed time: a corrected clock does not make an access last longer.
                var clock = host.Settings.Clock;
                if (kept.Value != null && clock.GetElapsedTime(kept.Asked) < kept.Lasts) return kept.Value;
                Check();
                var asked = clock.GetTimestamp();
                var (access, lifetime) = await Open(id, owner.Credentials.ObserveGoogle(id)?.Value, ct);
                Check();
                kept = (access, asked, lifetime - TimeSpan.FromMinutes(host.Settings.TokenRefreshMarginMinutes));
                return access;
            }
            // The saved sign-in is missing, cannot be used, belongs to another account or has other rights.
            catch (InvalidDataException) { throw Lost(); }
            finally { gate.Release(); }
        }
    }

    private async Task<(string Access, TimeSpan Lifetime)> Open(string id, string? bundle, CancellationToken ct) {
        try {
            var (sub, access, lifetime) = await new GoogleSignIn(drive).OpenAsync(bundle ?? throw new InvalidDataException(Text.Get(TextKey.GoogleConnectAgain)), ct);
            if (Connections.CreateGoogleId(sub) != id) throw new InvalidDataException(Text.Get(TextKey.GoogleAccountMismatch));
            return (access, lifetime);
        } catch (InvalidOperationException) { throw new RemoteReadStoppedException(TextKey.GoogleConnectAgain, Text.Get(TextKey.GoogleConnectAgain)); }
    }

    internal async Task<AccountInfo> Facts(Commands owner, string id, string? name, Dictionary<string, long?> stamps, CancellationToken ct) {
        string? access = null;
        try {
            var entry = owner.Credentials.ObserveGoogle(id);
            stamps.Add(id, entry?.Stamp);
            access = (await Open(id, entry?.Value, ct)).Access;
            var facts = await drive.AccountAsync(access, ct);
            return new(id, facts.Label, facts.Used, facts.Limit, Provider: Connections.GoogleService, Verified: true);
        } catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
            new DiagnosticLog().Line(RunLog.FailureTag(e));
            return new(id, name, Provider: Connections.GoogleService, Verified: access == null && e is (RemoteReadStoppedException or InvalidDataException) ? false : null);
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
            var resolved = await drive.FoldersAsync((await Open(id, entry?.Value, ct)).Access, parent, async (child, name) => {
                var row = new FolderChild(name, true, Id: child);
                if (ApiWire.Frame(PipeFrame.Output, new[] { row }).Length - sizeof(byte) > PipeFrame.MaximumPayload) throw new OverflowException();
                await page.Add(row);
            }, ct);
            await page.Flush(); Check();
            return new(ApiResult.Ok, new FolderCursor(null, null, resolved.Id, resolved.Name));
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
