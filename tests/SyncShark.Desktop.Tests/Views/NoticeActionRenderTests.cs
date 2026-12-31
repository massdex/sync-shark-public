using System.Windows.Media;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using Massdex.SyncShark.Desktop.Views.Notices;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Checks the Notices body in the existing offscreen workspace.</summary>
[Collection(nameof(WpfCollection))]
public sealed class NoticeActionRenderTests(WpfTestApp wpf)
{
    /// <summary>Retained files stay actionable without a section header, including when the list is empty.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public Task Retained_files_are_flat(string theme) => OnDispatcher(async () => {
        var host = new NoticeHost(new([TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account")]));
        var external = new RecordingExternalActions();
        var accounts = new ConnectionsViewModel(host,external); await accounts.LoadAccounts();
        var vm = new NoticesViewModel(host,new RecordingDialogService(),external,accounts:accounts);
        vm.Refresh(); await vm.Load; Picture(vm,theme,"empty");
        host.Retained = true; vm.Refresh(); await vm.Load; Picture(vm,theme,"retained","Drive stopped",names:("Account A",NoticeHost.Account));
        var row = Assert.Single(vm.FailedSaves); await row.Copy.ExecuteAsync(); await row.Open.ExecuteAsync();
        Assert.Equal(row.Save.LocalPath,Assert.Single(external.CopiedTexts));
        Assert.Equal(row.Save.LocalPath,Assert.Single(external.OpenedLocalFolders));
    });

    /// <summary>The list stays visible behind the unconfirmed Swap dialog.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public Task Swap_preview_keeps_the_list_visible(string theme) => OnDispatcher(async () => {
        var inner = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account")]);
        const string reason = "FailNameForbidden";
        inner.Items("p").Add((new("a:",reason,"Name.",Actions:["rename","swap","ignore"]),false));
        var host = new ViewModels.NoticeRenameTests.RenamingHost(inner);
        var dialogs = new RecordingDialogService(); var vm = new NoticesViewModel(host,dialogs, new RecordingExternalActions());
        vm.Refresh(); await vm.Load;
        await ViewModels.NoticeRenameTests.OpenHeldSwap(vm,host,dialogs,[new("a:",reason,"a:","id:a:","a_")],
            _ => Picture(vm,theme,"preview","a:"));
    });

    /// <summary>One loader in flight, then an accessible, persistent action result.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public Task Bulk_progress_and_results(string theme) => OnDispatcher(async () => {
        var inner = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account")]);
        inner.Items("p").Add(TestHost.Notice("In use","Notes/one.txt",null));
        inner.Items("p").Add(TestHost.Notice("Locked","Notes/two.txt",null));
        inner.Items("p").Add(TestHost.Notice("Hidden","Notes/three.txt",null,true));
        var host = new NoticeHost(inner);
        var vm = new NoticesViewModel(host,new RecordingDialogService(), new RecordingExternalActions()) { IsShown = () => inner.Present };
        vm.ShowVisible(inner.Pairs.Single()); vm.Ignored = true; await vm.Load; Picture(vm,theme,"ignored","three.txt");
        vm.Ignored = false; vm.Search = "Notes"; await vm.Load; Picture(vm,theme,"filtered","one.txt");
        var pending = vm.Retry.ExecuteAsync(vm.Choices);
        Picture(vm,theme,"first","Retry in progress",true); host.First.SetResult();
        await Task.WhenAny(host.Second.Task,pending); Assert.True(host.Second.Task.IsCompleted);
        Picture(vm,theme,"ongoing","1 queued for retry",true); host.Release.SetResult();
        await pending; await vm.Load; Picture(vm,theme,"success","2 queued for retry");
        host.Outcome = NoticeActionResult.Changed;
        await vm.Retry.ExecuteAsync(vm.Choices); await vm.Load; Picture(vm,theme,"mixed","Skipped because the notice changed: 1");
        host.Outcome = ApiResult.Unknown;
        await vm.Retry.ExecuteAsync(vm.Choices); await vm.Load; Picture(vm,theme,"unknown","may have been saved");
        inner.Present = true; vm.ApplyPairs(true); await vm.Load; Picture(vm,theme,"reconnected","2 current notices");
    });

    /// <summary>Only the row menu offers the stop action; Restore all brings back the current issue.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public Task Mute_is_an_item_action(string theme) => OnDispatcher(async () => {
        var host = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account")]);
        var item = new ItemInfo("Notes/example.txt",nameof(TextKey.DownloadIncomplete),"Incomplete",Actions:["ignore","mute"],Detail:"Connection lost");
        host.Items("p").Add((item,false));
        var vm = new NoticesViewModel(host,new RecordingDialogService(), new RecordingExternalActions()); vm.Refresh(); await vm.Load;
        var row = Assert.Single(vm.ActivityRows);
        Assert.False(vm.Mute.CanExecute(vm.Choices)); Assert.True(vm.Mute.CanExecute(row.Target));
        Assert.Equal(("Always Ignore This File","stop","pause"),(row.Mute.Label,row.Mute.Icon,NoticeActionDisplay.Ignore.Icon));
        Assert.Equal("Always Ignore This Folder",(row with { Target=row.Target with { Item=item with { IsFolder=true } } }).Mute.Label);
        Assert.DoesNotContain(item.Detail!,row.Subtitle!); vm.Detail=row; Picture(vm,theme,"download",item.Detail);
        await vm.Mute.ExecuteAsync(row.Target); vm.ApplyPairs(true); await vm.Load; // The host's signal.
        Assert.Empty(vm.ActivityRows); Assert.Equal(0,host.Pairs.Single().Notices);
        vm.Ignored=true; await vm.Load; var marker=Assert.Single(vm.ActivityRows);
        Assert.Equal(new[]{item.Path,"Always ignored"},marker.DetailFields.Select(f=>f.Value));
        Assert.False(vm.Mute.CanExecute(marker.Target)); Assert.True(vm.Restore.CanExecute(marker.Target));
        vm.Detail=marker; Picture(vm,theme,"muted","Always ignored");
        await vm.Restore.ExecuteAsync(vm.Choices); await vm.Load;
        vm.Ignored=false; await vm.Load; Assert.Equal(item,Assert.Single(vm.ActivityRows).Target.Item);
    });

    private Task OnDispatcher(Func<Task> exercise) {
        Task run=Task.CompletedTask; wpf.Run(_ => run=exercise()); return run;
    }

    private void Picture(NoticesViewModel vm,string theme,string name,string? expected = null,bool waiting = false,(string Shown,string Raw)? names = null) => wpf.Run(theme, app => {
        var view = new NoticesView { DataContext=vm, Width=544, Height=440, Background=(Brush)app.FindResource("Canvas") };
        view.Measure(new(view.Width,view.Height)); view.Arrange(new(0,0,view.Width,view.Height)); view.UpdateLayout();
        FolderChangesRenderTests.PictureFile(view,"Notices-"+name,theme);
        Assert.Empty(XamlSmokeTests.FindVisualChildren<Expander>(view));
        if (expected != null) Assert.Contains(XamlSmokeTests.FindVisualChildren<TextBlock>(view),b => Shown(b) && b.Text.Contains(expected));
        if (names is {} n) {
            var texts = XamlSmokeTests.FindVisualChildren<TextBlock>(view).Select(b => b.Text).ToArray();
            Assert.Equal(2,texts.Count(t => t == n.Shown)); Assert.DoesNotContain(n.Raw,texts);
        }
        Assert.Equal(waiting ? 1 : 0,XamlSmokeTests.FindVisualChildren<ProgressBar>(view).Count(Shown));
    });

    // Offscreen visuals have no presentation source, so IsVisible is false even for a rendered child.
    private static bool Shown(FrameworkElement element) {
        for (DependencyObject? node = element; node != null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement { Visibility: not Visibility.Visible }) return false;
        return element.ActualHeight > 0;
    }

    private sealed class NoticeHost(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        internal bool Retained { get; set; }
        internal const string Account = "id-a";
        internal string Outcome { get; set; } = NoticeActionResult.Done;
        internal TaskCompletionSource First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Second { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default) {
            if (Retained && method == HostMethods.DriveList) return new(ApiResult.Ok,new DriveStateRow[] { new(Account,null,false,"Drive stopped",null) });
            if (Retained && method == HostMethods.FailedSaves) return new(ApiResult.Ok,new FailedSaveRow[] { new(Account,"report.txt","Save failed",@"C:\Saved\report.txt") });
            if (input is AccountList) return new(ApiResult.Ok,new AccountInfo[] { new(Account,"Account A") });
            if (method != HostMethods.ItemRetry) return await Host.Call(method,input,ct);
            if (input is ItemList { Group:"In use" }) { await First.Task; return new(ApiResult.Ok,NoticeActionResult.Of([NoticeActionResult.Done])); }
            Second.TrySetResult(); await Release.Task;
            if (Outcome == ApiResult.Unknown) { Host.Present = false; return new(ApiResult.Unknown); }
            return new(ApiResult.Ok,NoticeActionResult.Of([Outcome]));
        }
    }
}
