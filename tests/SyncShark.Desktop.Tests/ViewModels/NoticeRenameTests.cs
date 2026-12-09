using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Notices;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public class NoticeRenameTests
{
    private const string Names = "FailNameForbidden";

    [Fact]
    public async Task A_group_rename_previews_once_and_confirms_only_the_admitted_lines()
    {
        var (vm, host, dialogs) = await Open();
        host.Preview = input => Reply(new Page<RenameLine>([Line("a:","a_",null),Line("b:","b_","clash"),Line("c:","c_","changed")],null));
        RenameForm? shown = null;
        dialogs.EditRename = form => { shown = form; return true; };
        await vm.Rename.ExecuteAsync(Group(vm,Names));
        var preview = Assert.Single(host.Renames,r => r.Preview);
        Assert.Equal(("reason",Names),(preview.GroupBy,preview.Group)); Assert.Empty(preview.Rows);
        Assert.NotNull(shown);
        Assert.Equal("Rename 1 items in Dropbox",shown!.ConfirmText);
        Assert.Equal("1 new names clash with another item. These are not renamed.",shown.ClashText);
        shown.ShowOnlyClashes = true; Assert.Equal(["b:"],shown.Shown.Select(l => l.Target));
        shown.ShowOnlyClashes = false; shown.Search = "c"; Assert.Equal(["c:"],shown.Shown.Select(l => l.Target));
        var confirm = Assert.Single(host.Renames,r => !r.Preview);
        Assert.Equal([("a:","a:","id:a:","a_")],confirm.Rows.Select(r => (r.Path,r.Target,r.Id,r.NewName)));
        Assert.Null(confirm.GroupBy);
        Assert.Equal("Renamed 1 items in Dropbox. The notices clear when Dropbox reports the change.",vm.Output);
    }

    [Fact]
    public async Task A_rename_too_large_for_one_step_shows_select_fewer_and_sends_no_confirm()
    {
        var (vm, host, dialogs) = await Open();
        foreach (Func<ItemRename,ApiResult> preview in new Func<ItemRename,ApiResult>[] {
            _ => Reply(new Page<RenameLine>([Line("a:","a_",null)],"a:")), _ => new(ApiResult.Unrepresentable), _ => throw new System.IO.InvalidDataException("message") })
        {
            host.Preview = preview; host.Renames.Clear(); var asked = false; dialogs.EditRename = _ => asked = true;
            await vm.Rename.ExecuteAsync(Group(vm,Names));
            Assert.Equal("Too many items for one step. Select fewer.",vm.Output);
            Assert.DoesNotContain(host.Renames,r => !r.Preview); Assert.False(asked);
        }
    }

    [Fact]
    public async Task Typed_names_and_swap_replacements_are_checked_before_anything_is_sent()
    {
        var (_, host, _) = await Open();
        host.Preview = input => Reply(new Page<RenameLine>([.. (input.Rows.Count == 0 ? [new RenameLine("a:",Names)] : input.Rows).Select(r => Line(r.Path,r.NewName ?? "a" + (input.Replacement ?? "_"),null))],null));
        var form = new RenameForm(host,new("p",[new("a:",Names)],true,Part:":"));
        await form.Preview();
        Assert.Equal("a_",Assert.Single(form.Lines).NewName); Assert.True(form.Ready);
        Assert.Equal("Replace \u201C:\u201D with:",form.SwapLabel);
        var sent = host.Renames.Count;
        form.Replacement = "?"; await form.Previewing;
        Assert.Equal("Windows cannot use ? either. Choose another replacement.",form.ErrorMessage); Assert.False(form.Ready);
        form.Replacement = "a/b"; await form.Previewing;
        Assert.Equal(sent,host.Renames.Count);
        form.Replacement = "-"; await form.Previewing;
        Assert.Equal("-",host.Renames.Last().Replacement); Assert.Equal("a-",Assert.Single(form.Lines).NewName);
        form.Replacement = ""; await form.Previewing;
        Assert.Null(host.Renames.Last().Replacement);
        sent = host.Renames.Count;
        form.Lines[0].NewName = ""; await form.Previewing;
        Assert.Equal("Type a new name.",form.ErrorMessage); Assert.False(form.Ready);
        form.Lines[0].NewName = "x/y"; await form.Previewing;
        Assert.Equal("A name cannot contain a slash.",form.ErrorMessage);
        Assert.Equal(sent,host.Renames.Count);
    }

    [Fact]
    public async Task A_line_whose_notice_cleared_is_dropped_and_does_not_block_editing_the_others()
    {
        var (_, host, _) = await Open();
        host.Preview = input => Reply(new Page<RenameLine>([.. input.Rows.Select(r => r.Path == "b:" ? new RenameLine("b:",Names,Outcome:NoticeActionResult.Changed) : Line(r.Path,r.NewName ?? "a_",null))],null));
        var form = new RenameForm(host,new("p",[new("a:",Names),new("b:",Names)],true));
        await form.Preview();
        Assert.Equal(["a:"],form.Lines.Select(l => l.Target)); Assert.True(form.Ready);
        form.Lines[0].NewName = "a2"; await form.Previewing;
        Assert.Null(form.ErrorMessage); Assert.True(form.Ready);
        Assert.Equal([("a:","a2")],form.Confirm().Rows.Select(r => (r.Path,r.NewName)));
    }

    [Fact]
    public async Task Rename_and_swap_are_offered_only_from_the_host_table()
    {
        var (vm, host, _) = await Open();
        NoticeTarget Row(params string[] actions) => new("p","Pair A",new("x:",Names,"Name.",Actions:actions),false);
        Assert.True(vm.Rename.CanExecute(Row("rename","keepDropboxOnly"))); Assert.False(vm.Rename.CanExecute(Row("keepDropboxOnly","ignore")));
        Assert.False(vm.Swap.CanExecute(Row("rename","swap")), "Swap needs an open Character group");
        Assert.True(Group(vm,Names).CanRename); Assert.False(Group(vm,Names).CanSwap);
        Assert.Empty(host.Renames);
    }

    private static async Task<(NoticesViewModel, RenamingHost, RecordingDialogService)> Open()
    {
        var inner = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account")]);
        foreach (var name in new[] { "a:", "b:", "c:" }) inner.Items("p").Add((new(name,Names,"Name.",Actions:["rename","keepDropboxOnly","ignore"]),false));
        var host = new RenamingHost(inner); var dialogs = new RecordingDialogService();
        var vm = new NoticesViewModel(host,dialogs);
        vm.GroupBy = ItemList.ByReason; await vm.Load;
        return (vm, host, dialogs);
    }
    private static NoticeGroup Group(NoticesViewModel vm,string reason) => vm.ActivityRows.OfType<NoticeGroup>().Single(g => g.Target.Item.Code == reason);
    private static RenameLine Line(string path,string newName,string? outcome) => new(path,Names,path,"id:" + path,newName,outcome);
    private static ApiResult Reply(object value) => new(ApiResult.Ok,value);

    // Answers item.rename: the scripted preview, and a Confirm that counts every sent line done; records every call.
    private sealed class RenamingHost(ReleasedCommandHost inner) : IStructuredHost
    {
        public List<ItemRename> Renames { get; } = [];
        public Func<ItemRename,ApiResult> Preview { get; set; } = _ => new(ApiResult.Failed);
        public string? UnavailableReason => inner.UnavailableReason;
        public event Action? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
        public IReadOnlyCollection<PairInfo> Pairs => inner.Pairs;
        public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default)
        {
            if (input is not ItemRename rename) return inner.Call(method,input,ct);
            lock (Renames) Renames.Add(rename);
            return Task.FromResult(rename.Preview ? Preview(rename) : Reply(new NoticeActionResult(new Dictionary<string,long> { ["done"] = rename.Rows.Count },null)));
        }
    }
}
