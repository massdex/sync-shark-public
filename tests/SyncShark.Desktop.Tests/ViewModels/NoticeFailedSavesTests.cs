using System.IO;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>The stopped drives and preserved saves above the notice list: when they are read and what a failed read says.</summary>
public sealed class NoticeFailedSavesTests
{
    /// <summary>A refused or broken read of either list is told with its own reason, keeps the bulk actions, and clears on the next good read.</summary>
    [Theory, InlineData(true, false), InlineData(true, true), InlineData(false, false), InlineData(false, true)]
    public async Task A_failed_read_is_shown_until_a_good_one(bool drives, bool throws)
    {
        var host = new SavesHost();
        var vm = new NoticesViewModel(host, new RecordingDialogService(), new RecordingExternalActions());
        host.Fail = method =>
        {
            if (method != (drives ? HostMethods.DriveList : HostMethods.FailedSaves)) return null;
            if (throws) throw new IOException("Bin unreadable");
            return new(ApiResult.Failed, Reason: "Bin unreadable");
        };
        vm.Refresh(); await vm.Load;
        Assert.Contains("Bin unreadable", vm.SavesError);
        Assert.Null(vm.ReadError);
        Assert.True(vm.Ignore.CanExecute(vm.Choices));
        host.Fail = _ => null;
        await vm.RefreshRead.ExecuteAsync(); await vm.Load;
        Assert.Null(vm.SavesError);
        Assert.Single(vm.FailedSaves);
    }

    /// <summary>Opening the page reads the saves once; search, filter and pair choices do not read them again.</summary>
    [Fact]
    public async Task Only_opening_or_refreshing_reads_the_saves()
    {
        var host = new SavesHost();
        var vm = new NoticesViewModel(host, new RecordingDialogService(), new RecordingExternalActions());
        vm.Refresh(); await vm.Load;
        Assert.Equal(2, host.SaveReads);
        vm.Search = "f"; await vm.Load;
        vm.Search = "fi"; await vm.Load;
        vm.Ignored = true; await vm.Load;
        vm.Ignored = false; await vm.Load;
        vm.SelectedPairId = "p"; await vm.Load;
        await vm.ClearFilters.ExecuteAsync(); await vm.Load;
        Assert.Equal(2, host.SaveReads);
        vm.Refresh(); await vm.Load;
        Assert.Equal(4, host.SaveReads);
    }

    private sealed class SavesHost : ForwardingHost
    {
        internal SavesHost() : base(new([TestHost.Pair("p", "Pair A", @"C:\Pair", "/Pair", "account")])) => Host.Items("p").Add(TestHost.Notice("In use", "file", null));
        internal Func<string, ApiResult?> Fail { get; set; } = _ => null;
        internal int SaveReads { get; private set; }
        public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            if (method != HostMethods.DriveList && method != HostMethods.FailedSaves) return Host.Call(method, input, ct);
            SaveReads++;
            object rows = method == HostMethods.DriveList ? Array.Empty<DriveStateRow>()
                : new FailedSaveRow[] { new("account", "report.txt", "Save failed", @"C:\Saved\report.txt") };
            return Task.FromResult(Fail(method) ?? new ApiResult(ApiResult.Ok, rows));
        }
    }
}
