using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.Settings;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Settings;

/// <summary>Account drives resolves names before publishing rows, so a delayed reply cannot undo a selection and only missing names are read.</summary>
public sealed class DriveSettingsTests
{
    /// <summary>A host whose drive list and account reads the test controls.</summary>
    internal sealed class Source : IStructuredHost
    {
        public string? UnavailableReason=>null;
        public event Action? Changed { add {} remove {} }
        public IReadOnlyCollection<PairInfo> Pairs=>[];
        internal DriveStateRow[] Drives=[];
        internal readonly Dictionary<string,AccountInfo> Facts=[];
        internal readonly List<string?> AccountReads=[];
        internal TaskCompletionSource? Hold;
        internal TaskCompletionSource? Reached;
        internal TaskCompletionSource<ApiResult> SetReply=new();
        internal readonly List<HostSettings> SettingsChanges=[];
        internal readonly List<DriveSet> Changes=[];
        internal ApiResult? NextSet;
        internal Task<DriveStateRow[]>? NextList;
        public async Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) {
            if(input is HostSettings settings && method == HostMethods.HostSetSettings) { SettingsChanges.Add(settings); return await SetReply.Task; }
            if(input is DriveSet change) { Changes.Add(change); if(Changes.Count>1 && NextSet is {} next) return next; return await SetReply.Task; }
            if(input is Empty && method==HostMethods.DriveList) {
                var held=NextList; NextList=null;
                return new(ApiResult.Ok,held==null ? Drives : await held);
            }
            if(input is AccountList query) {
                AccountReads.Add(query.Id);
                if(Hold is {} hold) { Hold=null; Reached?.TrySetResult(); await hold.Task.WaitAsync(ct); }
                return new(ApiResult.Ok,(query.Id==null ? Facts.Values : Facts.Values.Where(a=>a.Id==query.Id)).ToArray());
            }
            return new(ApiResult.Unsupported);
        }
    }

    // Thrown by our own code, as the app does; words of an exception that .NET throws are replaced.
    private static async Task<DriveStateRow[]> Refused(string reason) { await Task.Yield(); throw new System.IO.IOException(reason); }

    private static DriveStateRow Row(string account)=>new(account,null,false,null,null);

    private static (Source,ConnectionsViewModel) TwoAccounts() {
        var source=new Source();
        source.Facts["acct-a"]=new("acct-a","Alpha"); source.Facts["acct-b"]=new("acct-b","Beta");
        source.Drives=[Row("acct-a"),Row("acct-b")];
        var accounts=new ConnectionsViewModel(source,new RecordingExternalActions());
        return (source,accounts);
    }

    /// <summary>Completing a name lookup must not replace a selection made during the lookup.</summary>
    [Fact] public async Task A_delayed_name_reply_keeps_the_users_selection() {
        var (source,accounts)=TwoAccounts();
        await accounts.LoadAccounts();
        var drives=new DriveSettings(source,accounts);
        await drives.Read();
        source.Facts["acct-c"]=new("acct-c","Gamma");
        source.Drives=[Row("acct-a"),Row("acct-b"),Row("acct-c")];
        var reached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Reached=reached; source.Hold=hold;
        var read=drives.Read();
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        drives.Selected=drives.Accounts.Single(a=>a.Account=="acct-b");
        hold.SetResult();
        await read;
        Assert.Equal("acct-b",drives.Selected!.Account);
    }

    /// <summary>Cached drive names avoid another account read.</summary>
    [Fact] public async Task One_missing_name_reads_only_that_connection() {
        var (source,accounts)=TwoAccounts();
        await accounts.LoadAccounts("acct-a");
        source.AccountReads.Clear();
        var drives=new DriveSettings(source,accounts);
        await drives.Read();
        Assert.Equal(new string?[]{"acct-b"},source.AccountReads);
        Assert.Equal("Beta",accounts.Names["acct-b"]);
    }

    /// <summary>A saved drive is enabled even when its mount failed; deselection enables neither action.</summary>
    [Fact] public async Task Commands_follow_selected_preference_not_mount_success() {
        var (source,_)=TwoAccounts();
        var drives=new DriveSettings(source);
        Assert.False(drives.Enable.CanExecute(null)); Assert.False(drives.Disable.CanExecute(null)); Assert.False(drives.Settable);
        source.Drives[1]=source.Drives[1] with {Preference=new('Z',"Backup"),Error="Mount failed"};
        await drives.Read();
        Assert.True(drives.Enable.CanExecute(null)); Assert.False(drives.Disable.CanExecute(null));
        drives.Selected=source.Drives[1];
        Assert.False(drives.Enable.CanExecute(null)); Assert.True(drives.Disable.CanExecute(null));
        Assert.Equal("Mount failed",drives.Status);
    }

    /// <summary>Refresh does not end the pending change, and a rejected change can be retried.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Drive_change_blocks_both_actions_until_host_reports_outcome(bool enable) {
        var (source,_)=TwoAccounts(); var drives=new DriveSettings(source);
        var on=Row("acct-a") with {Preference=new('Z',"Backup"),Mounted=true};
        if(!enable) source.Drives[0]=on;
        await drives.Read(); var change=enable ? drives.Enable : drives.Disable;
        var pending=change.ExecuteAsync();
        await drives.Refresh.ExecuteAsync();
        Assert.Equal(enable ? "Setting up drive…" : "Turning off drive…",drives.Status);
        Assert.False(drives.Enable.CanExecute(null)); Assert.False(drives.Disable.CanExecute(null)); Assert.True(drives.Refresh.CanExecute(null));
        await drives.Enable.ExecuteAsync(); await drives.Disable.ExecuteAsync(); Assert.Single(source.Changes);
        source.SetReply.SetResult(new(ApiResult.Failed,Reason:"Drive change failed")); await pending;
        Assert.Equal("Drive change failed",drives.ErrorMessage); Assert.True(change.CanExecute(null));
        source.SetReply=new(); pending=change.ExecuteAsync(); Assert.Null(drives.ErrorMessage);
        source.Drives[0]=enable ? on : Row("acct-a"); source.SetReply.SetResult(new(ApiResult.Ok)); await pending;
        Assert.Equal(enable ? "Mounted" : "Not mounted",drives.Status);
        Assert.Equal(!enable,drives.Enable.CanExecute(null)); Assert.Equal(enable,drives.Disable.CanExecute(null));
    }

    /// <summary>The letter and the title follow each notification, as their bindings do: locked during the change, open again after a refusal.</summary>
    [Fact] public async Task A_refused_drive_leaves_its_letter_and_title_editable() {
        var (source,_)=TwoAccounts(); var drives=new DriveSettings(source); await drives.Read();
        bool? bound=null; drives.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(drives.Settable)) bound=drives.Settable; };
        var pending=drives.Enable.ExecuteAsync(); Assert.False(bound);
        source.SetReply.SetResult(new(ApiResult.Failed,Reason:"Drive change failed")); await pending;
        Assert.Equal("Drive change failed",drives.ErrorMessage); Assert.True(bound);
    }

    /// <summary>An in-flight Refresh cannot turn Enable back on after a successful mount.</summary>
    [Fact] public async Task Refresh_started_during_setup_cannot_restore_the_old_row() {
        var (source,_)=TwoAccounts(); var drives=new DriveSettings(source); await drives.Read();
        var setup=drives.Enable.ExecuteAsync(); var old=source.Drives;
        var delayed=new TaskCompletionSource<DriveStateRow[]>(); source.NextList=delayed.Task;
        var refresh=drives.Refresh.ExecuteAsync();
        source.Drives=[old[0] with {Preference=new('Z',"Backup"),Mounted=true},old[1]];
        source.SetReply.SetResult(new(ApiResult.Ok)); await setup;
        delayed.SetResult(old); await refresh;
        Assert.Equal("Mounted",drives.Status); Assert.False(drives.Enable.CanExecute(null)); Assert.True(drives.Disable.CanExecute(null));
    }

    /// <summary>A confirmed change supplies its own row even when the list service is unavailable.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Set_reply_updates_the_account_without_a_second_read(bool mounted) {
        var (source,_)=TwoAccounts(); var drives=new DriveSettings(source); await drives.Read();
        drives.Selected=drives.Accounts[1]; var other=drives.Accounts[0];
        var row=drives.Selected with {Preference=new('Z',"Backup"),Mounted=mounted,Error=mounted ? null : "Mount failed"};
        source.NextList=Refused("Refresh unavailable");
        var change=drives.Enable.ExecuteAsync();
        await drives.Refresh.ExecuteAsync(); Assert.Equal("Refresh unavailable",drives.ErrorMessage);
        source.NextList=Refused("Refresh still unavailable");
        source.SetReply.SetResult(new(mounted ? ApiResult.Ok : ApiResult.Failed,row,row.Error)); await change;
        Assert.Equal(row,drives.Selected); Assert.Equal(row,drives.Accounts[1]); Assert.Same(other,drives.Accounts[0]);
        Assert.Equal(row.Error ?? "Mounted",drives.Status); Assert.Equal(row.Error,drives.ErrorMessage);
        Assert.False(drives.Enable.CanExecute(null)); Assert.True(drives.Disable.CanExecute(null)); Assert.NotNull(source.NextList);
    }

    /// <summary>A change the host could not save is offered again through the page's own dialogs; No leaves the refusal.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task A_failed_save_asks_the_given_dialogs_to_try_again(bool again) {
        var (source,_)=TwoAccounts();
        var dialogs=new RecordingDialogService { ConfirmResult=again }; var drives=new DriveSettings(source,dialogs:dialogs); await drives.Read();
        var refused=source.SetReply; source.NextSet=new(ApiResult.Ok); var change=drives.Enable.ExecuteAsync();
        refused.SetResult(new(ApiResult.Failed,Refusal:global::SyncShark.Core.Contracts.TextKey.SettingsSaveFailed)); await change;
        Assert.Single(dialogs.Confirmations); Assert.Equal(again ? 2 : 1,source.Changes.Count); Assert.Equal(!again,drives.HasError);
    }

    /// <summary>A failed reconciliation cannot replace the host's specific refusal when no row was returned.</summary>
    [Fact] public async Task Rowless_refusal_keeps_its_reason_when_refresh_fails() {
        var (source,_)=TwoAccounts(); var drives=new DriveSettings(source); await drives.Read();
        source.SetReply.SetResult(new(ApiResult.Failed,Reason:"Setup refused"));
        source.NextList=Refused("Refresh unavailable"); using var log=new FailureLog();
        await drives.Enable.ExecuteAsync();
        Assert.Contains("Refresh unavailable",Assert.Single(log.Lines()));
        Assert.Contains("Setup refused",drives.ErrorMessage); Assert.Contains("Refresh unavailable",drives.ErrorMessage);
        Assert.Null(source.NextList);
    }

    /// <summary>The read when the tab opens leaves no line; the Refresh press leaves one.</summary>
    [Fact] public async Task The_tab_read_leaves_no_line_and_the_Refresh_press_leaves_one() {
        var (source,_)=TwoAccounts(); var drives=new DriveSettings(source);
        await FailureLog.Presses(()=>drives.Refresh.ExecuteAsync(new System.Windows.RoutedEventArgs()),[]);
        await FailureLog.Presses(()=>drives.Refresh.ExecuteAsync(),nameof(ClientKey.Refresh));
    }
}
