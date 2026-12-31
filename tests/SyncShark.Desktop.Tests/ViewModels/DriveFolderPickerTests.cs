using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>Drive folders have exact IDs, not paths. A terminal reply commits one list.</summary>
public sealed class DriveFolderPickerTests
{
    internal static AccountInfo Drive(string id) => new(id, "Personal", Provider: CliSyntax.GoogleService, Verified: true);
    internal sealed class Source(params PairInfo[] pairs) : ForwardingHost(new ReleasedCommandHost(pairs))
    {
        internal AccountInfo[] Accounts = [Drive("one"), Drive("two"), new("files")];
        internal List<ConnectAccount> Connects = [];
        internal List<(FolderChildren Request, CancellationToken Token)> Reads = [];
        internal FolderChild[][] Pages = [];
        internal Task<ApiResult>? Terminal, SignIn;
        internal string RootId = "root";
        internal static ApiResult Success(string id) => new(ApiResult.Ok, new FolderCursor(null, ParentId: id));
        /// <inheritdoc/>
        public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            if (input is AccountList) return Task.FromResult(new ApiResult(ApiResult.Ok, Accounts));
            if (input is ConnectAccount connect && method == HostMethods.AccountConnect) {
                Connects.Add(connect);
                return SignIn ?? Task.FromResult(new ApiResult(ApiResult.Ok, new AccountId(connect.Account ?? "one")));
            }
            if (input is AccountId remove && method == HostMethods.AccountDisconnect) {
                Accounts = Accounts.Where(row => row.Id != remove.Id).ToArray(); return Task.FromResult(ApiResult.Success);
            }
            return Host.Call(method, input, ct);
        }
        /// <inheritdoc/>
        public override async Task<ApiResult> StreamAsync<T>(string method, T input, Func<JsonElement,Task> output, CancellationToken ct)
        {
            if (input is not FolderChildren request) return await base.StreamAsync(method,input,output,ct);
            Reads.Add((request, ct));
            if (request.Side != null) return new(ApiResult.Ok, new FolderChild[] { new("Schedule.txt", false) });
            foreach (var page in Pages) await output(FilesReadTests.Source.Frame(page));
            return Terminal == null ? Success(request.ParentId is { Length: > 0 } id ? id : RootId) : await Terminal;
        }
    }

    /// <summary>Equal names stay separate through empty pages, rename and reordering; Back really reads again.</summary>
    [Fact]
    public async Task Twins_are_opened_refreshed_and_chosen_by_exact_id()
    {
        var a = new FolderChild("Plans", true, Id: "a"); var b = a with { Id = "A" };
        var host = new Source { Pages = [[a], [], [b]] };
        var picker = new DriveFolderPicker(host, "one", () => { });
        await picker.Load(ClientKey.ChooseDriveFolder);
        Assert.Equal(new FolderChildren(null,null,"",true,"one",ParentId:""), Assert.Single(host.Reads).Request);
        Assert.Equal(new string?[] { "A", "a" }, picker.Rows.Select(row => row.Id));
        await picker.Choose.ExecuteAsync(); Assert.Equal(ClientText.Format(ClientKey.ChosenFolder, "My Drive", "root"), picker.Status);
        picker.Selected = picker.Rows.First();
        var renamed = b with { Name = "plans/child" }; host.Pages = [[renamed], [a]];
        await picker.Refresh.ExecuteAsync(); Assert.Null(picker.Status); Assert.Equal(renamed, picker.Selected);
        host.Pages = []; await picker.Open.ExecuteAsync(); Assert.Equal("A", host.Reads.Last().Request.ParentId);
        await picker.Choose.ExecuteAsync(); Assert.Equal("Chosen: plans/child (A). This choice is not saved.", picker.Status);
        host.Pages = [[a]]; await picker.Back.ExecuteAsync(); Assert.Equal("root", host.Reads.Last().Request.ParentId);
        Assert.Equal(a, Assert.Single(picker.Rows)); Assert.Null(picker.Selected);
        picker.Selected = a; host.Pages = [[b]]; await picker.Refresh.ExecuteAsync(); Assert.Null(picker.Selected);
    }

    /// <summary>Rows received before a failed or mismatched terminal cannot be used, even after a successful choice.</summary>
    [Theory, InlineData(ApiResult.Partial, "root"), InlineData(ApiResult.Failed, "root"), InlineData(ApiResult.Ok, null), InlineData(ApiResult.Ok, "Root")]
    public async Task Only_a_complete_matching_reply_makes_a_choice(string status, string? id)
    {
        var host = new Source { Pages = [[new("Plans", true, Id: "child")]] };
        var picker = new DriveFolderPicker(host, "one", () => { });
        await picker.Load(ClientKey.ChooseDriveFolder); await picker.Choose.ExecuteAsync();
        var gate = new TaskCompletionSource<ApiResult>(); host.Terminal = gate.Task;
        var pending = picker.Refresh.ExecuteAsync(); Assert.Empty(picker.Rows); Assert.False(picker.Choose.CanExecute(null));
        Assert.Equal(ClientText.Get(ClientKey.OpeningFolder), picker.Status);
        gate.SetResult(new(status, new FolderCursor(null, ParentId: id))); await pending;
        Assert.Empty(picker.Rows); Assert.False(picker.Choose.CanExecute(null)); Assert.False(picker.Open.CanExecute(null));
        Assert.False(string.IsNullOrEmpty(picker.Status)); Assert.NotEqual(ClientText.Get(ClientKey.OpeningFolder), picker.Status);
        host.Terminal = null; await picker.Refresh.ExecuteAsync(); Assert.True(picker.Choose.CanExecute(null));
    }

    /// <summary>A late refresh in the same account cannot replace its successor or clear its choice.</summary>
    [Fact]
    public async Task Refresh_discards_late_pages_and_navigation_cancels_the_read()
    {
        var source = new Source(); var dialogs = new RecordingDialogService();
        using var shell = new ShellViewModel(TestHost.CreateHost(), new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), source);
        await shell.LoadAsync(); var home = shell.SelectedNavigation;
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Accounts);
        await shell.Accounts.Browse.ExecuteAsync("one");
        var picker = Assert.Single(shell.Accounts.VisibleRows, row => row.Picker != null).Picker!;
        var gate = new TaskCompletionSource<ApiResult>(); source.Terminal = gate.Task;
        source.Pages = [[new("Older", true, Id: "old")]]; var first = picker.Refresh.ExecuteAsync();
        source.Terminal = null; source.Pages = [[new("Later", true, Id: "new")]];
        await picker.Refresh.ExecuteAsync(); await picker.Choose.ExecuteAsync(); var chosen = picker.Status;
        gate.SetResult(Source.Success("root")); await first;
        Assert.Equal("new", Assert.Single(picker.Rows).Id); Assert.NotNull(chosen); Assert.Equal(chosen, picker.Status);
        gate = new(); source.Terminal = gate.Task; var last = picker.Refresh.ExecuteAsync();
        shell.SelectedNavigation = home; Assert.True(source.Reads.Last().Token.IsCancellationRequested);
        gate.SetResult(Source.Success("root")); await last;
        Assert.False(picker.Choose.CanExecute(null)); Assert.All(shell.Accounts.VisibleRows, row => Assert.Null(row.Picker));
    }

    /// <summary>A host ignoring cancellation cannot publish a late root to either card.</summary>
    [Fact]
    public async Task Switching_accounts_cancels_and_forgets_the_previous_listing()
    {
        var gate = new TaskCompletionSource<ApiResult>(); var host = new Source { Terminal = gate.Task };
        var vm = new ConnectionsViewModel(host, new RecordingExternalActions()); await vm.LoadAccounts();
        var first = vm.Browse.ExecuteAsync("one"); var old = Assert.Single(vm.VisibleRows, row => row.Picker != null).Picker!;
        host.Terminal = null; await vm.Browse.ExecuteAsync("two");
        Assert.True(host.Reads.First().Token.IsCancellationRequested); gate.SetResult(Source.Success("late")); await first;
        Assert.False(old.Choose.CanExecute(null)); var current = Assert.Single(vm.VisibleRows, row => row.Picker != null).Picker!;
        Assert.Equal("two", current.Account); Assert.Equal("root", current.Current.Id);
        await current.Close.ExecuteAsync(); Assert.All(vm.VisibleRows, row => Assert.Null(row.Picker));
    }
}
