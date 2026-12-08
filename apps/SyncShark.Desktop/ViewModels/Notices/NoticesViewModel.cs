using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>The owning pair and item returned by a current-notices query.</summary>
public sealed record NoticeTarget(string PairId, string PairName, ItemInfo Item, bool Hidden);

/// <summary>The selected pair's current notices and the actions available on them.</summary>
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
    private long generation, projection;
    private object[] roots = [];
    private readonly HashSet<(string Folder,string Reason)> expanded = [];
    internal Task Load { get; private set; } = Task.CompletedTask;
    private bool applyingGroup;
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
        ClearFilters = Command(() => { search=""; ignored=false; pair=Pairs.FirstOrDefault(); OnPropertyChanged(nameof(Search)); OnPropertyChanged(nameof(Ignored)); Refresh(); });
        RefreshRead = Command(Refresh);
        ToggleGroup = Command<NoticeGroup>(group => { if (!expanded.Remove(group.Key)) expanded.Add(group.Key); ShowRows(); });
        Retry = Action(CanRetry, t => host.Call("item.retry", new ItemPath(t.PairId,t.Item.Path!)), group => group.CanRetry);
        Ignore = Action(CanIgnore, t => host.Call("item.setIgnored",new SetIgnored(t.PairId,t.Item.Path!,true)), group => group.CanIgnore);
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
    internal static bool CanRetry(NoticeTarget target) => Allows(target,"retry");
    internal static bool CanIgnore(NoticeTarget target) => !target.Hidden && Allows(target,"ignore");
    private NoticeTarget? Target(object? parameter) => parameter is null ? Detail?.Target : parameter as NoticeTarget;
    private AsyncRelayCommand Action(Func<NoticeTarget,bool> allowed, Func<NoticeTarget,Task<ApiResult>?> send, Func<NoticeGroup,bool>? bulk = null) => Bind(async parameter =>
    {
        if (parameter is NoticeGroup group)
        {
            applyingGroup = true;
            try {
                Output = await Task.Run(async () => {
                    int failures = 0; string? firstFailure = null, last = null;
                    foreach (var member in group.Members) {
                        var result = await send(member.Target)!;
                        last = HostOutcomeText.ForPair(member.PairName,result);
                        if (!result.IsOk()) { failures++; firstFailure ??= last; }
                    }
                    return failures == 0 ? last! : Text.DesktopText.Format("NoticeGroupFailed",failures,group.Members.Length,firstFailure);
                });
            } finally { applyingGroup = false; Refresh(); }
            return;
        }
        if (Target(parameter) is not {} target || send(target) is not {} pending) return;
        var reply = await pending;
        if (reply.IsOk()) Refresh();
        Output = HostOutcomeText.ForPair(target.PairName,reply);
    }, parameter => parameter is NoticeGroup g ? !applyingGroup && bulk?.Invoke(g) == true : Target(parameter) is {} target && !string.IsNullOrEmpty(target.Item.Path) && allowed(target));

    /// <summary>Pairs available for filtering.</summary>
    public IReadOnlyCollection<PairInfo> Pairs { get; private set; }
    /// <summary>Pair whose current notices are displayed.</summary>
    public AsyncRelayCommand ClearFilters { get; }
    public AsyncRelayCommand RefreshRead { get; }
    public PairInfo? Pair { get => pair; set { if (!rebinding && SetProperty(ref pair,value)) Refresh(); } }
    /// <summary>Show ignored notices instead of visible notices.</summary>
    public bool Ignored { get => ignored; set { if (SetProperty(ref ignored,value)) Refresh(); } }
    /// <summary>Filter host text and paths without making another host call.</summary>
    public string Search { get => search; set { if (SetProperty(ref search,value)) { OnPropertyChanged(nameof(FilterActive)); Load = Filter(); } } }
    /// <summary>Current page rows after filtering.</summary>
    public IReadOnlyList<ItemInfo> Rows { get; private set; } = [];
    public string? ReadError { get; private set; }
    public bool FilterActive => Search.Length!=0 || Ignored || Pair != Pairs.FirstOrDefault();
    public string HeaderStatus => ReadError ?? ItemCountLabel;
    public string ItemCountLabel => ReadError != null && Rows.Count == 0 ? string.Empty : Text.DesktopText.Format("NoticeItemCount",Rows.Count);
    private NoticeRow ToRow(PairInfo owner, ItemInfo item, bool hidden) => new(new(owner.Definition.Id,owner.Definition.Name,item,hidden),null,this) { CopyPath = copyPath };
    public IReadOnlyList<object> ActivityRows { get; private set; } = [];
    public AsyncRelayCommand ToggleGroup { get; }
    internal bool IsExpanded(NoticeGroup group) => expanded.Contains(group.Key);
    public object? SelectedRow { get => Detail; set => Detail = value as NoticeRow; }
    /// <summary>Capture the list's pair and visibility with its selection.</summary>
    public ItemInfo? Row
    {
        get => Detail?.Target.Item;
        set => Detail = value != null && pair != null ? ToRow(pair, value, Ignored) : null;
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

    private async Task Filter()
    {
        var version = ++projection; var source = items; var owner = pair; var hidden = Ignored; var query = Search;
        var snapshot = source.Count == 0 || owner == null ? (Items: (IReadOnlyList<ItemInfo>)Array.Empty<ItemInfo>(), Groups: Array.Empty<object>()) : await Task.Run(() => {
            var matches = query.Length == 0 ? source : source.Where(i => i.Path?.Contains(query,StringComparison.OrdinalIgnoreCase) == true ||
                i.Text?.Contains(query,StringComparison.OrdinalIgnoreCase) == true).ToArray();
            return (Items: matches, Groups: NoticeGroup.Build(matches.Select(i => ToRow(owner,i,hidden))));
        });
        if (version != projection) return;
        Rows = snapshot.Items; roots = snapshot.Groups; ShowRows();
        OnPropertyChanged(nameof(Rows)); OnPropertyChanged(nameof(ItemCountLabel)); OnPropertyChanged(nameof(HeaderStatus));
    }
    private void ShowRows()
    {
        ActivityRows = expanded.Count == 0 ? roots : roots.SelectMany(row => row is NoticeGroup g && g.Expanded ? g.Members.Prepend<object>(g) : [row]).ToArray();
        OnPropertyChanged(nameof(ActivityRows));
    }

    /// <summary>Read current notices for this pair, discarding superseded responses.</summary>
    public void Refresh()
    {
        Pairs = host.Pairs;
        var nextPair = Pairs.FirstOrDefault(p => p.Definition.Id == pair?.Definition.Id) ?? Pairs.FirstOrDefault();
        if (applyingGroup && scope == (nextPair?.Definition.Id,Ignored)) return;
        var read = Interlocked.Increment(ref generation);
        rebinding=true;
        try {
            pair=null; OnPropertyChanged(nameof(Pair));
            OnPropertyChanged(nameof(Pairs));
            pair=nextPair; OnPropertyChanged(nameof(Pair));
        } finally { rebinding=false; }
        OnPropertyChanged(nameof(FilterActive));
        var next=(pair?.Definition.Id,Ignored);
        if(scope!=next) { scope=next; Row=null; items=[]; expanded.Clear(); ReadError=null; OnPropertyChanged(nameof(ReadError)); Load = Filter(); }
        Reading = pair != null;
        if (pair != null) Load = ReadNotices(pair.Definition.Id,Ignored,read);
    }
    private async Task ReadNotices(string id,bool hidden,long read)
    {
        try
        {
            var result = await Task.Run(async () => {
                var rows = new List<ItemInfo>(); string? after = null;
                do {
                    if (read != Interlocked.Read(ref generation)) return (rows, error: (string?)null);
                    var reply = await host.Call("item.list",new ItemList(id,hidden ? ItemList.Ignored : ItemList.Notices,after));
                    if (!reply.IsOk() || HostOutcomeText.Data<Page<ItemInfo>>(reply) is not {} page)
                        return (rows, error: reply.Reason ?? Text.DesktopText.Get(reply.Status switch {
                            ApiResult.NotRunning => "ConnectionNotRunningTitle", ApiResult.NotTrusted => "ConnectionNotTrustedTitle",
                            ApiResult.Unsupported => "ConnectionIncompatibleTitle", ApiResult.NotReady or ApiResult.Unavailable => "ConnectionNoAnswerTitle",
                            _ => "NoticeUnreadable"
                        }));
                    rows.AddRange(page.Items); after = page.Next;
                } while (after != null);
                return (rows, error: (string?)null);
            });
            if (read != generation) return;
            if (result.error != null) { Failed(result.error); return; }
            items = result.rows; ReadError = null; OnPropertyChanged(nameof(ReadError)); await Filter();
        }
        catch (Exception) { if (read == generation) Failed(Text.DesktopText.Get("NoticeUnreadable")); }

        finally { if (read == generation) Reading=false; }

        void Failed(string reason) {
            ReadError=Text.DesktopText.Format("NoticeRefreshFailed",reason.TrimEnd('.'));
            OnPropertyChanged(nameof(ReadError)); OnPropertyChanged(nameof(ItemCountLabel)); OnPropertyChanged(nameof(HeaderStatus));
        }
    }
}
