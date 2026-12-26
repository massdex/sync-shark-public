using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>A newer Desktop sign-in replaces an older one; only the newest sign-in's rows and outcome are shown.</summary>
public sealed class ConnectRestartTests
{
    // The first sign-in waits like an abandoned browser tab until the host replaces it; later calls go to the fixture host.
    private sealed class AbandonedFirstConnect(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        internal readonly TaskCompletionSource<ApiResult> First = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int connects;
        public override Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default) =>
            method == HostMethods.AccountConnect && ++connects == 1 ? First.Task : Host.Call(method,input,ct);
    }

    // The first sign-in succeeds but its account list is held; the second sign-in fails.
    private sealed class HeldFirstList(ReleasedCommandHost inner, Task<ApiResult>? second = null) : ForwardingHost(inner)
    {
        internal readonly TaskCompletionSource FirstList = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int connects, lists;
        public override async Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default)
        {
            if (method == HostMethods.AccountConnect && ++connects == 2)
                return second == null ? new ApiResult(ApiResult.Failed, Reason: "denied") : await second;
            if (method == HostMethods.For<AccountList>() && ++lists == 1) await FirstList.Task;
            return await Host.Call(method,input,ct);
        }
    }

    // Starts a sign-in whose account list is held, then a newer one that fails; returns the older run and the shown error.
    private static async Task<(HeldFirstList Host, ConnectionsViewModel Accounts, Task Older, string? Shown)> OlderHeldBehindFailedNewer()
    {
        var host = new HeldFirstList(new ReleasedCommandHost([]));
        var accounts = new ConnectionsViewModel(host, new RecordingExternalActions());
        var older = accounts.Connect.ExecuteAsync();
        await accounts.Connect.ExecuteAsync();
        return (host, accounts, older, accounts.ErrorMessage);
    }

    /// <summary>A refresh before the browser returns cannot replace the current sign-in or its new account.</summary>
    [Fact]
    public async Task Refresh_during_sign_in_preserves_the_new_account_and_result()
    {
        var inner = new ReleasedCommandHost([]);
        var host = new AbandonedFirstConnect(inner);
        var accounts = new ConnectionsViewModel(host, new RecordingExternalActions());
        ApiResult? shown = null;
        var pending = accounts.ConnectAccount(reply => shown = reply);
        await accounts.RefreshAccount.ExecuteAsync();
        Assert.Empty(accounts.Names);

        var success = await inner.Call(HostMethods.AccountConnect, new Empty());
        host.First.SetResult(success);
        await pending;
        Assert.Same(success, shown);
        Assert.Equal(Assert.IsType<AccountId>(success.Value).Id, Assert.Single(accounts.Names).Key);
    }

    /// <summary>A late sign-in success cannot displace an independent refresh while the next sign-in is cancelled.</summary>
    [Fact]
    public async Task Late_sign_in_success_keeps_the_pending_account_refresh()
    {
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inner = new ReleasedCommandHost([]) { HoldReplies = first.Task };
        var host = new HeldFirstList(inner, second.Task);
        var accounts = new ConnectionsViewModel(host, new RecordingExternalActions());
        var older = accounts.Connect.ExecuteAsync();
        inner.HoldReplies = null;
        var newer = accounts.Connect.ExecuteAsync();
        var refresh = accounts.RefreshAccount.ExecuteAsync();
        first.SetResult();
        await older;
        second.SetResult(new ApiResult(ApiResult.Cancelled));
        await newer;
        host.FirstList.SetResult();
        await refresh;
        Assert.Single(accounts.Names);
        Assert.Null(accounts.ReadFailure);
        Assert.False(accounts.Reading);
    }

    /// <summary>An older sign-in whose account list finishes late publishes neither its rows nor its outcome over a newer one.</summary>
    [Fact]
    public async Task An_older_sign_in_finishing_late_does_not_publish_over_the_newer_outcome()
    {
        var (host, accounts, older, shown) = await OlderHeldBehindFailedNewer();
        Assert.NotNull(shown);
        host.FirstList.SetResult();
        await older;
        Assert.Equal(shown, accounts.ErrorMessage);
        Assert.Empty(accounts.Ids);
    }

    /// <summary>An older sign-in whose account list fails late does not publish its read failure over the newer outcome.</summary>
    [Fact]
    public async Task An_older_sign_in_failing_late_does_not_publish_its_read_failure()
    {
        var (host, accounts, older, shown) = await OlderHeldBehindFailedNewer();
        host.FirstList.SetException(new InvalidOperationException("stale read"));
        await older;
        Assert.Equal(shown, accounts.ErrorMessage);
        Assert.Null(accounts.ReadFailure);
        Assert.False(accounts.Reading);
    }

    /// <summary>An older sign-in whose connect call fails late leaves its cause in the log and does not publish its error over the newer outcome.</summary>
    [Fact]
    public async Task An_older_sign_in_throwing_late_does_not_publish_its_error()
    {
        var host = new AbandonedFirstConnect(new ReleasedCommandHost([]));
        var accounts = new ConnectionsViewModel(host, new RecordingExternalActions());
        var older = accounts.Connect.ExecuteAsync();
        await accounts.Connect.ExecuteAsync();
        Assert.Null(accounts.ErrorMessage);
        var failure = Assert.Single(await FailureLog.Of(async () => { host.First.SetException(new InvalidOperationException("stale connect")); await older; }));
        Assert.Equal((HostMethods.AccountConnect, nameof(InvalidOperationException) + ": stale connect"), failure);
        Assert.Null(accounts.ErrorMessage);
        Assert.Single(accounts.Ids);
    }

    /// <summary>Connect stays available while a sign-in is pending; the newer one is shown and the replaced reply is not.</summary>
    [Fact]
    public async Task Connect_again_replaces_a_pending_sign_in_and_shows_only_the_newest_reply()
    {
        var host = new AbandonedFirstConnect(new ReleasedCommandHost([]));
        var accounts = new ConnectionsViewModel(host, new RecordingExternalActions());
        var abandoned = accounts.Connect.ExecuteAsync();
        Assert.True(accounts.Connect.CanExecute(null));
        await accounts.Connect.ExecuteAsync();
        host.First.SetResult(new ApiResult(ApiResult.Failed, Reason: "replaced"));
        await abandoned;
        Assert.Null(accounts.ErrorMessage);
        Assert.Single(accounts.Ids);
    }
}
