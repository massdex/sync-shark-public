using System.IO;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels;

namespace Massdex.SyncShark.Desktop.Tests.Host;

public sealed class SetupClaimTests
{
    /// <summary>A failed status read needs no preceding setup wait to schedule another read.</summary>
    [Fact]
    public async Task Failed_status_read_rearms_even_without_an_installer()
    {
        // Opening a directory as a claim file fails before discovery, even on a cold start.
        using var live = new LiveHost(Path.TrimEndingDirectorySeparator(Path.GetTempPath()), Guid.NewGuid().ToString("N"));
        var wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        live.HostChanged += (_, _) => wake.TrySetResult();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => live.GetStatusAsync(default));
        Assert.NotNull(live.UnavailableReason);
        await wake.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Exclusive_claim_blocks_start_and_its_release_signals_a_status_read_even_if_file_remains()
    {
        var path = Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Assert.False(SetupClaim.IsHeld(path));
        using var live = new LiveHost(path, Guid.NewGuid().ToString("N"));
        var wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        live.HostChanged += (_,_) => wake.TrySetResult();
        try
        {
            using (File.Open(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
            {
                Assert.True((await live.GetStatusAsync(default)).IsUpdating);
                Assert.Equal(HostStartStatus.Updating,(await live.StartHostAsync(default)).Status);
                Assert.False(wake.Task.IsCompleted);
            }
            await wake.Task.WaitAsync(TimeSpan.FromSeconds(10));
            wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.Equal(ApiResult.NotRunning,(await live.GetStatusAsync(default)).Reply.Status);
            await wake.Task.WaitAsync(TimeSpan.FromSeconds(10)); // The deploy can start the host after setup exits.
            Assert.True(File.Exists(path));
            Assert.False(SetupClaim.IsHeld(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Mid_update_startup_shows_one_message_and_no_start_action_until_reconnected()
    {
        var host = TestHost.CreateHost();
        var reader = new TestHostProxy(host) { StatusHook = _ => Task.FromResult(StatusRead.Installing) };
        using var shell = new ShellViewModel(reader,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),host.Commands);
        await shell.LoadAsync();
        shell.Tray.SetFeedOpen(true);
        Assert.True(shell.ShowConnectionPanel);
        Assert.Equal(DesktopText.Get("UpdateInProgress"),shell.ConnectionTitle);
        Assert.Null(shell.ConnectionDetail);
        Assert.False(shell.StartHostCommand.CanExecute(null)); Assert.False(shell.ShowCheckAgainButton);
        Assert.Equal(shell.ConnectionTitle,shell.Tray.HeaderStatus); Assert.Null(shell.Tray.FeedError);
        Assert.False(shell.Tray.CanAct);
        reader.StatusHook = _ => Task.FromResult<StatusRead>(new(new(ApiResult.NotRunning),null,[]));
        await shell.RefreshAsync();
        Assert.True(shell.StartHostCommand.CanExecute(null)); Assert.False(shell.Tray.IsUpdating);
        reader.StatusHook = null;
        await shell.RefreshAsync();
        Assert.False(shell.ShowConnectionPanel); Assert.True(shell.IsInteractionEnabled);
        Assert.NotEqual(TrayState.Updating,shell.Tray.State); Assert.True(shell.Tray.CanAct);
    }
}
