using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels;

namespace Massdex.SyncShark.Desktop.Tests.Host;

public sealed class LiveCommandPageTests
{
    [Fact]
    public async Task Delete_requires_the_PC_file_warning_and_cancel_never_replays()
    {
        var host = new WaitingHost();
        var dialogs = new RecordingDialogService { ConfirmResult = false };
        var delete = ReleasedCommand.Catalog.Single(c => c.Key == "DeleteNotice");
        var status = ReleasedCommand.Catalog.Single(c => c.Key == "Status");
        var page = new LiveCommandPage("test", [delete, status], host, dialogs, CancellationToken.None);
        foreach (var field in page.Fields) field.Value = field.Flag.TrimStart('-');
        await page.Run.ExecuteAsync();
        Assert.Contains("Permanently delete the PC copy for pair pair at rel?", Assert.Single(dialogs.Confirmations).Message);
        Assert.Equal(0, host.Calls);
        dialogs.ConfirmResult = true;
        var pending = page.Run.ExecuteAsync();
        WpfTestApp.Run(_ => {
            var view = new Massdex.SyncShark.Desktop.Views.Shell.LiveCommandView { DataContext = page };
            view.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.FrameworkElement.UnloadedEvent));
            view.DataContext = null;
            Assert.False(host.Invocation.IsCancellationRequested);
        });
        page.Selected = status;
        Assert.Same(delete, page.Selected);
        Assert.False(page.CanSelect);
        await page.Cancel.ExecuteAsync();
        await pending;
        Assert.Contains("Outcome unknown", page.Output);
        Assert.Contains("terminal", page.Output);
        Assert.True(page.CanSelect);
        Assert.Equal(1, host.Calls);
    }

    private sealed class WaitingHost : IReleasedHost
    {
        internal CancellationToken Invocation { get; private set; }
        internal int Calls { get; private set; }
        public async Task<CommandReply> ExecuteAsync(ReleasedCommand command, IReadOnlyList<(string Flag, string Value)> options,
            Action<string>? line = null, CancellationToken cancellation = default)
        {
            Invocation = cancellation;
            Calls++;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var stop = cancellation.Register(() => done.SetResult());
            await done.Task;
            return new(-1, "terminal", "", ReplyState.Lost);
        }
    }
}
