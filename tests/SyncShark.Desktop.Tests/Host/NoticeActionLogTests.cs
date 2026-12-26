using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.Tests.Host;

/// <summary>What a notice action writes to the log.</summary>
[Collection(nameof(WpfCollection))]
public sealed class NoticeActionLogTests(WpfTestApp wpf)
{
    /// <summary>Only bound attempts write diagnostics, off the UI thread, even when no host was ready.</summary>
    [Fact]
    public async Task Notice_attempt_logs_once_without_operands_and_a_failed_log_does_not_change_the_reply()
    {
        Task run = Task.CompletedTask;
        wpf.Run(_ => run = Check());
        await run;

        static async Task Check()
        {
            var ui = Environment.CurrentManagedThreadId;
            var lines = new List<string>();
            var name = Guid.NewGuid().ToString("N");
            using var live = new LiveHost(System.IO.Path.Combine(System.IO.Path.GetTempPath(), name), name, (line, _, _) => {
                Assert.NotEqual(ui, Environment.CurrentManagedThreadId);
                lines.Add(line);
                throw new System.IO.IOException("fixture");
            });
            var page = new ItemList("private-pair", ItemList.Notices, GroupBy: ItemList.ByReason, Group: "private-reason", Search: "private-search");
            await live.GetStatusAsync(default);
            await live.Call(HostMethods.ItemRetry, new ItemPath(page.Pair, "private-path"));
            await live.Call(HostMethods.For<ItemRename>(), new ItemRename(page.Pair, [], Preview: true));
            Assert.Empty(lines);
            var send = ((IStructuredHost)live).BindNoticeAction();
            var reply = await send(HostMethods.ItemRetry, page, default);
            var line = Assert.Single(lines);
            Assert.Equal(ApiResult.Unavailable, reply.Status);
            Assert.Contains(HostMethods.ItemRetry, line);
            Assert.Contains(reply.Status, line);
            Assert.DoesNotContain("private-", line);
            Assert.DoesNotContain(Environment.NewLine, line);
        }
    }
}
