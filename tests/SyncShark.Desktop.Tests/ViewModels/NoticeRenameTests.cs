using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.Notices;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public class NoticeRenameTests
{
    private const string Names = "FailNameForbidden";

    /// <summary>The path of an item whose name Windows refuses opens its folder on the web, where the item is; any other path is copied.</summary>
    [Theory, InlineData(Names,"Sub/a:b","https://www.dropbox.com/home/Pair/Sub"), InlineData(Names,"a:b","https://www.dropbox.com/home/Pair"), InlineData("FailLocalInUse","Sub/a",null)]
    public async Task A_refused_names_path_opens_its_folder_in_Dropbox(string code,string path,string? link) {
        var pair = TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); var external = new RecordingExternalActions();
        var vm = new NoticesViewModel(new ReleasedCommandHost([pair]),new RecordingDialogService(),external);
        await vm.ToRow(pair,new(path,code),false).DetailFields.Single(f => f.Value == path).Command!.ExecuteAsync();
        Assert.Equal(link == null ? [] : new[] { link },external.OpenedLinks); Assert.Equal(link == null ? [path] : Array.Empty<string>(),external.CopiedTexts);
    }

    [Fact]
    public async Task A_filtered_rename_previews_once_and_confirms_only_the_admitted_lines()
    {
        var (vm, host, dialogs) = await Open();
        host.Preview = input => Reply(new Page<RenameLine>([Line("a:","a_",null),Line("b:","b_","clash"),Line("c:","c_",NoticeActionResult.Word(global::SyncShark.Core.Contracts.RenameOutcome.Unusable))],null));
        RenameForm? shown = null;
        dialogs.EditRename = form => { form.Previewing.GetAwaiter().GetResult(); shown = form; return true; };
        await vm.Rename.ExecuteAsync(vm.Choices);
        var preview = Assert.Single(host.Renames,r => r.Preview);
        Assert.Equal(("reason",Names),(preview.GroupBy,preview.Group)); Assert.Empty(preview.Rows);
        Assert.NotNull(shown);
        Assert.Equal("Rename in Dropbox (1)",shown!.ConfirmText);
        Assert.Equal("Name conflicts: 1. Items with conflicting names won't be renamed.",shown.ClashText);
        shown.ShowOnlyClashes = true; Assert.Equal(["b:"],shown.Shown.Select(l => l.Target));
        shown.ShowOnlyClashes = false; shown.Search = "c"; Assert.Equal(["c:"],shown.Shown.Select(l => l.Target));
        var confirm = Assert.Single(host.Renames,r => !r.Preview);
        Assert.Equal([("a:","a:","id:a:","a_")],confirm.Rows.Select(r => (r.Path,r.Target,r.Id,r.NewName)));
        Assert.Null(confirm.GroupBy);
        Assert.Null(vm.ErrorMessage); Assert.StartsWith("Renamed in Dropbox: 1.",vm.ActionText);
        Assert.Equal(["bind","preview","confirm"],host.Order);
    }

    /// <summary>A rename the provider did not confirm is distinct from one it refused.</summary>
    [Fact]
    public async Task A_mixed_rename_reports_every_outcome_without_claiming_uncertain_changes_failed()
    {
        var (vm,host,dialogs) = await Open();
        host.Preview = _ => Reply(new Page<RenameLine>([Line("a:","a_",null),Line("b:","b_",null),Line("c:","c_",null)],null));
        host.Outcomes = NoticeActionResult.Of(["done","busy","unconfirmed"]);
        dialogs.EditRename = _ => true;
        await vm.Rename.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Single(host.Renames,r => !r.Preview);
        Assert.Contains("Renamed in Dropbox: 1",vm.ActionText); Assert.Contains("1 failed: Dropbox couldn't process the request. Try again later.",vm.ActionText);
        Assert.Contains("1: Sync Shark couldn't confirm the rename.",vm.ActionText);
    }

    [Fact]
    public async Task A_set_swap_previews_only_the_searched_notices_and_its_edits_send_the_lines()
    {
        var (vm, host, dialogs) = await Open();
        vm.Search = "b"; await vm.Load;
        Assert.Equal(["b:"],vm.ActivityRows.Select(r => r.Target.Item.Path));
        host.Preview = input => Reply(new Page<RenameLine>([Line("b:","b_",null)],null));
        var prior = vm.Load;
        dialogs.EditRename = form => {
            form.Previewing.GetAwaiter().GetResult(); form.Replacement = "-"; form.Previewing.GetAwaiter().GetResult();
            vm.ApplyPairs(true,force:true);
            return false;
        };
        await vm.Swap.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.NotSame(prior,vm.Load);
        Assert.Null(vm.ActionText); Assert.Equal(["bind","preview","preview"],host.Order);
        Assert.Equal([("reason",(string?)Names,(string?)"b",0),(null,null,null,1)],host.Renames.Select(r => (r.GroupBy,r.Group,r.Search,r.Rows.Count)));
    }

    [Fact]
    public async Task The_box_opens_before_the_preview_answers()
    {
        var (vm, host, dialogs) = await Open();
        var form = await OpenHeldSwap(vm, host, dialogs, [Line("a:","a_",null)]);
        var row = Assert.Single(form.Lines);
        Assert.Equal(("a:", "a_"), (row.Target, row.NewName));
    }

    internal static async Task<RenameForm> OpenHeldSwap(NoticesViewModel vm, RenamingHost host,
        RecordingDialogService dialogs, RenameLine[] lines, Action<RenameForm>? layout = null)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var answer = new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Also unblock a regression that waits synchronously before ExecuteAsync returns.
        using var cancel = deadline.Token.Register(() => answer.TrySetCanceled());
        host.PendingPreview = answer.Task;
        RenameForm? opened = null;
        dialogs.EditRename = form => { layout?.Invoke(form); opened = form; return false; };
        try
        {
            await vm.Swap.ExecuteAsync(vm.Choices).WaitAsync(deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            Assert.True(opened != null,vm.ErrorMessage);
            Assert.False(opened.Previewing.IsCompleted);
            Assert.Empty(opened.Lines);
            Assert.False(opened.Ready);
        }
        finally { answer.TrySetResult(Reply(new Page<RenameLine>(lines, null))); }
        await opened.Previewing.WaitAsync(deadline.Token);
        Assert.True(Assert.Single(host.Renames).Preview);
        Assert.Equal(lines.Length, opened.Lines.Length);
        Assert.True(opened.Ready);
        return opened;
    }

    [Fact]
    public async Task A_rename_too_large_for_one_step_says_select_fewer_in_the_box_and_sends_no_confirm()
    {
        var (vm, host, dialogs) = await Open();
        foreach (Func<ItemRename,ApiResult> preview in new Func<ItemRename,ApiResult>[] {
            _ => Reply(new Page<RenameLine>([Line("a:","a_",null)],"a:")), _ => new(ApiResult.Unrepresentable), _ => throw new System.IO.InvalidDataException("message") })
        {
            host.Preview = preview; host.Renames.Clear(); string? said = null;
            dialogs.EditRename = form => { form.Previewing.GetAwaiter().GetResult(); said = form.ErrorMessage; return form.Ready; };
            await vm.Rename.ExecuteAsync(vm.Choices);
            Assert.Equal("Too many items for one step. Select fewer.",said);
            Assert.DoesNotContain(host.Renames,r => !r.Preview);
        }
    }

    [Fact]
    public async Task Typed_names_and_swap_replacements_are_checked_before_anything_is_sent()
    {
        var (_, host, _) = await Open();
        host.Preview = input => Reply(new Page<RenameLine>([.. (input.Rows.Count == 0 ? [new RenameLine("a:",Names)] : input.Rows).Select(r => Line(r.Path,r.NewName ?? "a" + (input.Replacement ?? "_"),null))],null));
        var form = new RenameForm(host,new("p",[new("a:",Names)],true,Part:":"),swap:true);
        await form.Preview();
        Assert.Equal("Swap Character",form.Title); Assert.Equal("Swap Character",NoticeActionDisplay.Swap.Label);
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

        // With no character chosen, Swap gives every character Windows refuses the one replacement.
        var mixed = new RenameForm(host,new("p",[new("a:",Names)],true),swap:true);
        Assert.Equal("Replace every character Windows cannot use with:",mixed.SwapLabel);
        mixed.Replacement = "-"; await mixed.Previewing;
        Assert.Equal(("-",null),(host.Renames.Last().Replacement,host.Renames.Last().Part));
        Assert.Null(new RenameForm(host,new("p",[new("a:",Names)],true)).SwapLabel);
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

    /// <summary>A notice that clears after the first preview takes its line, valid or not, out of the box.</summary>
    [Fact]
    public async Task A_line_that_clears_during_editing_leaves_the_box()
    {
        var (_, host, _) = await Open();
        host.Preview = _ => Reply(new Page<RenameLine>([Line("a:","a_",null),Line("b:","b_",null)],null));
        var form = new RenameForm(host,new("p",[new("a:",Names),new("b:",Names)],true));
        await form.Preview();
        host.Preview = _ => Reply(new Page<RenameLine>([Line("a:","a2",null),Line("b:","b_",NoticeActionResult.Changed)],null));
        form.Lines[0].NewName = "a2"; await form.Previewing;
        Assert.Equal(["a:"],form.Lines.Select(l => l.Target)); Assert.Equal(form.Lines,form.Shown);
    }

    /// <summary>Typing keeps the rows and the published list, cancels the preview it replaces, and never hides the row being typed in.</summary>
    [Fact]
    public async Task Typing_updates_the_rows_in_place()
    {
        var (_, host, _) = await Open();
        var clash = NoticeActionResult.Word(global::SyncShark.Core.Contracts.RenameOutcome.Clash);
        host.Preview = _ => Reply(new Page<RenameLine>([Line("a:","a_",clash),Line("b:","b_",null)],null));
        var form = new RenameForm(host,new("p",[new("a:",Names),new("b:",Names)],true));
        await form.Preview();
        form.ShowOnlyClashes = true;
        var (row,shown) = (Assert.Single(form.Shown),form.Shown);
        var published = 0; form.PropertyChanged += (_,e) => { if (e.PropertyName == nameof(form.Shown)) published++; };
        host.Preview = input => Reply(new Page<RenameLine>([.. input.Rows.Select(r => Line(r.Path,r.NewName ?? "b_",null))],null));
        var held = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.PendingPreview = new TaskCompletionSource<ApiResult>().Task; host.Asked = held.SetResult;
        row.NewName = "x"; var replaced = form.Previewing;
        var asked = await held.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(asked.IsCancellationRequested); Assert.Equal(2,host.Renames.Count(r => r.Preview));
        host.PendingPreview = null; host.Asked = null;
        row.NewName = "xy"; await form.Previewing;
        Assert.True(asked.IsCancellationRequested);
        await replaced.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Same(row,form.Lines[0]); Assert.Same(shown,form.Shown); Assert.Equal(0,published);
        Assert.Equal(("xy",(string?)null),(row.NewName,row.Status)); Assert.True(form.Ready);
        form.ShowOnlyClashes = false; form.ShowOnlyClashes = true;
        Assert.Empty(form.Shown);
    }

    [Fact]
    public async Task Rename_and_swap_are_offered_only_from_the_host_table()
    {
        var (vm, host, _) = await Open();
        NoticeTarget Row(params string[] actions) => new("p","Pair A",new("x:",Names,"Name.",Actions:actions),false);
        Assert.True(vm.Rename.CanExecute(Row("rename","keepDropboxOnly"))); Assert.False(vm.Rename.CanExecute(Row("keepDropboxOnly","ignore")));
        Assert.True(vm.Swap.CanExecute(Row("rename","swap"))); Assert.False(vm.Swap.CanExecute(Row("rename")));
        // The filtered set is offered what the host offers on its summary.
        Assert.True(vm.Rename.CanExecute(vm.Choices)); Assert.True(vm.Swap.CanExecute(vm.Choices)); Assert.False(vm.Exclude.CanExecute(vm.Choices));
        Assert.Empty(host.Renames);
    }

    private static async Task<(NoticesViewModel, RenamingHost, RecordingDialogService)> Open()
    {
        var inner = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account")]);
        foreach (var name in new[] { "a:", "b:", "c:" }) inner.Items("p").Add((new(name,Names,"Name.",Actions:["rename","swap","keepDropboxOnly","ignore"]),false));
        var host = new RenamingHost(inner); var dialogs = new RecordingDialogService();
        var vm = new NoticesViewModel(host,dialogs, new RecordingExternalActions());
        vm.Refresh(); await vm.Load;
        vm.Choices.Reasons.Single().Selected = true; await vm.Load;
        return (vm, host, dialogs);
    }
    private static RenameLine Line(string path,string newName,string? outcome) => new(path,Names,path,"id:" + path,newName,outcome);
    private static ApiResult Reply(object value) => new(ApiResult.Ok,value);

    // Answers item.rename: the scripted preview, and a Confirm that counts every sent line done; records every call.
    internal sealed class RenamingHost(ReleasedCommandHost inner) : ForwardingHost(inner), IStructuredHost
    {
        public NoticeActionResult? Outcomes { get; set; }
        public List<string> Order { get; } = [];
        public Func<string,object,CancellationToken,Task<ApiResult>> BindNoticeAction() {
            Order.Add("bind");
            return (method,input,ct) => { Order.Add("confirm"); return Call(method,input,ct); };
        }
        public List<ItemRename> Renames { get; } = [];
        internal Task<ApiResult>? PendingPreview { get; set; }
        /// <summary>Takes the token of a preview once its answer is settled on.</summary>
        internal Action<CancellationToken>? Asked { get; set; }
        public Func<ItemRename,ApiResult> Preview { get; set; } = _ => new(ApiResult.Failed);
        public override Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default)
        {
            if (input is not ItemRename rename) return Host.Call(method,input,ct);
            var pending = PendingPreview;
            lock (Renames) { Renames.Add(rename); if (rename.Preview) Order.Add("preview"); }
            if (rename.Preview) { Asked?.Invoke(ct); return pending?.WaitAsync(ct) ?? Task.FromResult(Preview(rename)); }
            return Task.FromResult(Reply(Outcomes ?? new NoticeActionResult(new Dictionary<string,long> { ["done"] = rename.Rows.Count },null)));
        }
    }
}
