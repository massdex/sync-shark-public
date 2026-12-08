using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Notices;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public class NoticeStateActionTests
{
    private const string InUse = "FailLocalInUse";

    [Fact]
    public async Task A_group_that_fits_gets_one_preview_and_one_confirm_of_exactly_the_previewed_rows()
    {
        var (vm, host, dialogs) = await Open();
        host.Preview = input => Reply(new Page<FolderStateOutcome>([Outcome("a/1","stopSync"),Outcome("a/2","changed")],null));
        await vm.Exclude.ExecuteAsync(Group(vm,InUse));
        var preview = Assert.Single(host.Saves,s => s.Preview);
        Assert.Equal(("reason",InUse,"both"),(preview.GroupBy,preview.Group,preview.State)); Assert.Empty(preview.Rows);
        var request = Assert.Single(dialogs.Confirmations);
        Assert.Equal("Exclude 1 items",request.ConfirmText); Assert.Contains("Changed since the preview",request.Message);
        var confirm = Assert.Single(host.Saves,s => !s.Preview);
        Assert.Equal([("a/1","both",InUse,"stopSync")],confirm.Rows.Select(r => (r.Path,r.State,r.Notice,r.Outcome)));
        Assert.Equal("Done: 1 items.",vm.Output);

        // Ticked rows are sent as rows; a refusal on this PC is shown and never confirmed.
        host.Saves.Clear(); dialogs.Confirmations.Clear();
        vm.ToggleGroup.Execute(Group(vm,"FailNameForbidden")); await vm.Load;
        foreach (var row in vm.ActivityRows.OfType<NoticeRow>()) row.Ticked = true;
        host.Preview = input => Reply(new Page<FolderStateOutcome>([.. input.Rows.Select(r => Outcome(r.Path,r.Path == "m" ? "onPc" : "removePc"))],null));
        await vm.KeepDropboxOnly.ExecuteAsync(Group(vm,"FailNameForbidden"));
        Assert.Equal(["m","n"],host.Saves.First().Rows.Select(r => r.Path).Order());
        Assert.Equal("Keep 1 items in Dropbox only",Assert.Single(dialogs.Confirmations).ConfirmText);
        Assert.Equal(["n"],host.Saves.Last().Rows.Select(r => r.Path));
    }

    [Fact]
    public async Task A_group_too_large_for_one_step_shows_select_fewer_and_writes_nothing()
    {
        var (vm, host, dialogs) = await Open();
        foreach (Func<SetExclusion,ApiResult> preview in new Func<SetExclusion,ApiResult>[] {
            _ => Reply(new Page<FolderStateOutcome>([Outcome("a/1","stopSync")],"a/1")),
            _ => new(ApiResult.Unrepresentable),
            _ => throw new System.IO.InvalidDataException("message") })
        {
            host.Preview = preview; host.Saves.Clear();
            await vm.Exclude.ExecuteAsync(Group(vm,InUse));
            Assert.Equal("Too many items for one step. Select fewer.",vm.Output);
            Assert.DoesNotContain(host.Saves,s => !s.Preview); Assert.Empty(dialogs.Confirmations);
        }
    }

    [Fact]
    public async Task State_actions_are_offered_only_from_the_host_table()
    {
        var (vm, host, _) = await Open();
        NoticeTarget Row(string code,params string[] actions) => new("p","Pair A",new("x",code,"Text.",Actions:actions),false);
        Assert.False(vm.SyncAgain.CanExecute(Row("InfoAppearedOnPc"))); Assert.False(vm.KeepNotSynced.CanExecute(Row("InfoAppearedOnPc")));
        Assert.True(vm.SyncAgain.CanExecute(Row("InfoAppearedOnPc","syncAgain"))); Assert.True(vm.KeepNotSynced.CanExecute(Row("InfoAppearedOnPc","keepNotSynced")));
        Assert.False(vm.Exclude.CanExecute(Row(InUse,"retry","ignore"))); Assert.True(vm.Exclude.CanExecute(Row(InUse,"exclude")));
        Assert.False(vm.KeepDropboxOnly.CanExecute(Row("FailNameForbidden","ignore"))); Assert.True(vm.KeepDropboxOnly.CanExecute(Row("FailNameForbidden","keepDropboxOnly")));
        Assert.True(vm.Exclude.CanExecute(Group(vm,InUse))); Assert.False(vm.KeepDropboxOnly.CanExecute(Group(vm,InUse)));
        Assert.False(vm.Exclude.CanExecute(Group(vm,"FailNameForbidden"))); Assert.True(vm.KeepDropboxOnly.CanExecute(Group(vm,"FailNameForbidden")));
        Assert.Empty(host.Saves);
    }

    private static async Task<(NoticesViewModel, SavingHost, RecordingDialogService)> Open()
    {
        var inner = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account")]);
        foreach (var name in new[] { "a/1", "a/2" }) inner.Items("p").Add((new(name,InUse,"In use.",Actions:["retry","exclude","ignore"]),false));
        foreach (var name in new[] { "m", "n" }) inner.Items("p").Add((new(name,"FailNameForbidden","Name.",Actions:["keepDropboxOnly","ignore"]),false));
        var host = new SavingHost(inner); var dialogs = new RecordingDialogService();
        var vm = new NoticesViewModel(host,dialogs);
        vm.Refresh(); await vm.Load;
        return (vm, host, dialogs);
    }
    private static NoticeGroup Group(NoticesViewModel vm,string reason) => vm.ActivityRows.OfType<NoticeGroup>().Single(g => g.Target.Item.Code == reason);
    private static FolderStateOutcome Outcome(string path,string outcome) => new(path,"synced","synced",false,"both",outcome,null,null,"notKnown",[],[]);
    private static ApiResult Reply(object value) => new(ApiResult.Ok,value);

    // Answers pair.setExclusion: the scripted preview, and a Confirm that counts every sent row done; records every Save.
    private sealed class SavingHost(ReleasedCommandHost inner) : IStructuredHost
    {
        public List<SetExclusion> Saves { get; } = [];
        public Func<SetExclusion,ApiResult> Preview { get; set; } = _ => new(ApiResult.Failed);
        public string? UnavailableReason => inner.UnavailableReason;
        public event Action? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
        public IReadOnlyCollection<PairInfo> Pairs => inner.Pairs;
        public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default)
        {
            if (input is not SetExclusion save) return inner.Call(method,input,ct);
            lock (Saves) Saves.Add(save);
            return Task.FromResult(save.Preview ? Preview(save) : Reply(new NoticeActionResult(new Dictionary<string,long> { ["done"] = save.Rows.Count },null)));
        }
    }
}
