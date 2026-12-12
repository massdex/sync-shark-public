using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using Massdex.SyncShark.Desktop.ViewModels.Settings;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Settings;

/// <summary>Account drives resolves names before publishing rows, so a delayed reply cannot undo a selection and only missing names are read.</summary>
public sealed class DriveSettingsTests
{
    /// <summary>A host whose drive list and account reads the test controls.</summary>
    private sealed class Source : IStructuredHost
    {
        public string? UnavailableReason=>null;
        public event Action? Changed { add {} remove {} }
        public IReadOnlyCollection<PairInfo> Pairs=>[];
        internal DriveStateRow[] Drives=[];
        internal readonly Dictionary<string,AccountInfo> Facts=[];
        internal readonly List<string?> AccountReads=[];
        internal TaskCompletionSource? Hold;
        internal TaskCompletionSource? Reached;
        public async Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) {
            if(input is Empty && method==HostMethods.DriveList) return new(ApiResult.Ok,Drives);
            if(input is AccountList query) {
                AccountReads.Add(query.Id);
                if(Hold is {} hold) { Hold=null; Reached?.TrySetResult(); await hold.Task.WaitAsync(ct); }
                return new(ApiResult.Ok,(query.Id==null ? Facts.Values : Facts.Values.Where(a=>a.Id==query.Id)).ToArray());
            }
            return new(ApiResult.Unsupported);
        }
    }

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
}
