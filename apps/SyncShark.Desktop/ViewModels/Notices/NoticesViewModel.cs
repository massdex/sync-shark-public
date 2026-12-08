using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>The owning pair and item returned by a current-notices query.</summary>
public sealed record NoticeTarget(string PairId, string PairName, ItemInfo Item, bool Hidden);

/// <summary>Current notices and the commands shared by the page, Home and tray.</summary>
public sealed class NoticesViewModel : ViewModelBase
{
    private readonly IStructuredHost host;
    private PairInfo? pair;
    private bool rebinding;
    private NoticeRow? detail;
    private readonly Func<string, AsyncRelayCommand> copyPath;
    private IReadOnlyList<ItemInfo> items = [];
    private (string? Id,bool Hidden) scope;
    private bool ignored;
    private string search = string.Empty, output = string.Empty;
    private long generation;
    private bool reading;
    public bool Reading { get => reading; private set => SetProperty(ref reading,value); }

    /// <summary>Bind commands to an explicit row or the page's selected notice.</summary>
    public NoticesViewModel(IStructuredHost host, IDialogService dialogs, IExternalActions? external = null)
    {
        this.host = host;
        external ??= new WpfExternalActions();
        copyPath = path => Command(() => external.CopyText(path));
        Pairs = host.Pairs;
        pair = Pairs.FirstOrDefault();
        ClearFilters = Command(() => { search=""; ignored=false; pair=Pairs.FirstOrDefault(); OnPropertyChanged(nameof(Search)); OnPropertyChanged(nameof(Ignored)); Filter(); Refresh(); });
        RefreshRead = Command(Refresh);
        Retry = Action(t => Allows(t,"retry"), t => host.Call("item.retry", new ItemPath(t.PairId,t.Item.Path!)));
        Ignore = Action(t => !t.Hidden && Allows(t,"ignore"), t => host.Call("item.setIgnored",new SetIgnored(t.PairId,t.Item.Path!,true)));
        Restore = Action(t => t.Hidden && Allows(t,"restore"), t => host.Call("item.setIgnored",new SetIgnored(t.PairId,t.Item.Path!,false)));
        AsyncRelayCommand Folder(Func<NoticeTarget,bool> allowed,FolderChangeRow.Option from,FolderChangeRow.Option to) => Bind(async parameter=>{
            if(Target(parameter) is not {} t || await FolderSave.Confirm(host,dialogs,t.PairId,[new(t.Item.Path!,from,to)]) is not {} reply) return;
            Output=HostOutcomeText.ForPair(t.PairName,reply); if(reply.IsOk()) Refresh();
        },parameter=>Target(parameter) is { Hidden:false, Item.Path:{Length:>0} } t && allowed(t));
        SyncAgain=Folder(t=>t.Item.Appeared(),FolderChangeRow.Both,FolderChangeRow.Synced);
        KeepNotSynced=Action(t=>!t.Hidden && t.Item.Appeared(),t=>host.Call("pair.setExclusion",new SetExclusion(t.PairId,[new(t.Item.Path!,FolderStateChange.NotSynced)])));
        Exclude=Folder(t=>!t.Item.Appeared(),FolderChangeRow.Synced,FolderChangeRow.Both);
        Delete = Action(t => !t.Hidden && Allows(t,"deleteRefusedVersion") && !string.IsNullOrEmpty(t.Item.Version), t =>
            dialogs.Confirm(ConfirmRequest.DeletePcFile(t.PairName,t.Item.Path!))
                ? host.Call("item.deleteRefusedVersion",new DeleteRefusedVersion(t.PairId,t.Item.Path!,t.Item.Version!)) : null);
    }

    private static bool Allows(NoticeTarget target,string action) => target.Item.Actions?.Contains(action) == true;
    private NoticeTarget? Target(object? parameter) => parameter is null ? Detail?.Target : parameter as NoticeTarget;
    private AsyncRelayCommand Action(Func<NoticeTarget,bool> allowed, Func<NoticeTarget,Task<ApiResult>?> send) => Bind(async parameter =>
    {
        if (Target(parameter) is not {} target || send(target) is not {} pending) return;
        var reply = await pending;
        if (reply.IsOk()) Refresh();
        Output = HostOutcomeText.ForPair(target.PairName,reply);
    }, parameter => Target(parameter) is {} target && !string.IsNullOrEmpty(target.Item.Path) && allowed(target));

    /// <summary>Pairs available for filtering.</summary>
    public IReadOnlyCollection<PairInfo> Pairs { get; private set; }
    /// <summary>Pair whose current notices are displayed.</summary>
    public AsyncRelayCommand ClearFilters { get; }
    public AsyncRelayCommand RefreshRead { get; }
    public PairInfo? Pair { get => pair; set { if (!rebinding && SetProperty(ref pair,value)) Refresh(); } }
    /// <summary>Show ignored notices instead of visible notices.</summary>
    public bool Ignored { get => ignored; set { if (SetProperty(ref ignored,value)) Refresh(); } }
    /// <summary>Filter host text and paths without making another host call.</summary>
    public string Search { get => search; set { if (SetProperty(ref search,value)) { OnPropertyChanged(nameof(FilterActive)); Filter(); } } }
    /// <summary>Current page rows after filtering.</summary>
    public IReadOnlyList<ItemInfo> Rows { get; private set; } = [];
    public string? ReadError { get; private set; }
    public bool FilterActive => Search.Length!=0 || Ignored || Pair != Pairs.FirstOrDefault();
    public string HeaderStatus => ReadError ?? ItemCountLabel;
    public string ItemCountLabel => ReadError != null && Rows.Count == 0 ? string.Empty : Text.DesktopText.Format("NoticeItemCount",Rows.Count);
    private NoticeRow ToRow(PairInfo owner, ItemInfo item) => new(new(owner.Definition.Id,owner.Definition.Name,item,Ignored),null,this) { CopyPath = copyPath };
    public IEnumerable<NoticeRow> ActivityRows => pair is {} p ? Rows.Select(item => ToRow(p, item)) : [];
    /// <summary>Capture the list's pair and visibility with its selection.</summary>
    public ItemInfo? Row
    {
        get => Detail?.Target.Item;
        set => Detail = value != null && pair != null ? ToRow(pair, value) : null;
    }
    public NoticeRow? Detail
    {
        get => detail;
        set
        {
            detail = value;
            OnPropertyChanged(nameof(Row));
            OnPropertyChanged();
            foreach (var command in new[] { Retry, Ignore, Restore, Exclude, SyncAgain, KeepNotSynced, Delete }) command.RaiseCanExecuteChanged();
        }
    }
    /// <summary>Last host outcome, including an unknown result.</summary>
    public string Output { get => output; private set => SetProperty(ref output,value); }
    /// <summary>Retry the item.</summary>
    public AsyncRelayCommand Retry { get; }
    /// <summary>Hide the notice.</summary>
    public AsyncRelayCommand Ignore { get; }
    /// <summary>Unhide the notice, not the file.</summary>
    public AsyncRelayCommand Restore { get; }
    /// <summary>Open the folder-change confirmation with Not synced selected.</summary>
    public AsyncRelayCommand Exclude { get; }
    public AsyncRelayCommand SyncAgain { get; }
    public AsyncRelayCommand KeepNotSynced { get; }
    /// <summary>Confirm deletion of the refused version only.</summary>
    public AsyncRelayCommand Delete { get; }

    private void Filter()
    {
        Rows = search.Length == 0 ? items : items.Where(i =>
            i.Path?.Contains(search,StringComparison.OrdinalIgnoreCase) == true ||
            i.Text?.Contains(search,StringComparison.OrdinalIgnoreCase) == true).ToList();
        if (Row != null && !Rows.Contains(Row)) Row = null;
        OnPropertyChanged(nameof(Rows)); OnPropertyChanged(nameof(ItemCountLabel)); OnPropertyChanged(nameof(HeaderStatus)); OnPropertyChanged(nameof(ActivityRows));
    }

    /// <summary>Read current notices for this pair, discarding superseded responses.</summary>
    public void Refresh()
    {
        var read = ++generation;
        Pairs = host.Pairs;
        var nextPair = Pairs.FirstOrDefault(p => p.Definition.Id == pair?.Definition.Id) ?? Pairs.FirstOrDefault();
        rebinding=true;
        try {
            pair=null; OnPropertyChanged(nameof(Pair));
            OnPropertyChanged(nameof(Pairs));
            pair=nextPair; OnPropertyChanged(nameof(Pair));
        } finally { rebinding=false; }
        OnPropertyChanged(nameof(FilterActive));
        var next=(pair?.Definition.Id,Ignored);
        if(scope!=next) { scope=next; Row=null; items=[]; ReadError=null; OnPropertyChanged(nameof(ReadError)); Filter(); }
        Reading = pair != null;
        if (pair != null) _ = ReadNotices(pair.Definition.Id,Ignored,read);
    }
    private async Task ReadNotices(string id,bool hidden,long read)
    {
        try
        {
            var result = new List<ItemInfo>(); string? after = null;
            do
            {
                var reply = await host.Call("item.list",new ItemList(id,hidden ? ItemList.Ignored : ItemList.Notices,after));
                if (read != generation) return;
                if (!reply.IsOk() || HostOutcomeText.Data<Page<ItemInfo>>(reply) is not {} page)
                {
                    Failed(reply.Reason ?? Text.DesktopText.Get(reply.Status switch {
                        ApiResult.NotRunning => "ConnectionNotRunningTitle", ApiResult.NotTrusted => "ConnectionNotTrustedTitle",
                        ApiResult.Unsupported => "ConnectionIncompatibleTitle", ApiResult.NotReady or ApiResult.Unavailable => "ConnectionNoAnswerTitle",
                        _ => "NoticeUnreadable"
                    }));
                    return;
                }
                result.AddRange(page.Items); after = page.Next;
            } while (after != null);
            items = result;
            ReadError=null; OnPropertyChanged(nameof(ReadError)); Filter();
        }
        catch (Exception) { if (read == generation) Failed(Text.DesktopText.Get("NoticeUnreadable")); }

        finally { if (read == generation) Reading=false; }

        void Failed(string reason) {
            ReadError=Text.DesktopText.Format("NoticeRefreshFailed",reason.TrimEnd('.'));
            OnPropertyChanged(nameof(ReadError)); OnPropertyChanged(nameof(ItemCountLabel)); OnPropertyChanged(nameof(HeaderStatus));
        }
    }
}
