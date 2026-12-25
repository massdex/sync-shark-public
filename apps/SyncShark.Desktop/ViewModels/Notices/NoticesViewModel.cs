using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>Current notices for the selected pairs as one flat list, one row per notice, narrowed by the filter; actions act on one row, or,
/// given <see cref="Choices"/>, on the whole filtered set.</summary>
public sealed partial class NoticesViewModel : ViewModelBase
{
    private readonly IStructuredHost host;
    private PairInfo? pair;
    private readonly bool hasPicker;
    private NoticeRow? detail;
    private readonly Func<string, AsyncRelayCommand> copyPath;
    private (string? Id,bool Hidden) scope;
    private bool ignored;
    private string search = string.Empty;
    // The one page shown: where it starts and where the page after it starts.
    private ((string Pair,string? Key)? After,(string Pair,string? Key)? Next) page;
    private IReadOnlyCollection<PairInfo> owners = [];
    private (string Id,string Text)? progress;
    private long generation;
    private CancellationTokenSource reads = new();
    internal NoticeRow[] Roots { get; private set; } = [];
    private const string NoticeRetryAll = nameof(NoticeRetryAll);
    private const string NoticeIgnoreAll = nameof(NoticeIgnoreAll);
    private const string NoticeUnhideAll = nameof(NoticeUnhideAll);
    internal Task Load { get; private set; } = Task.CompletedTask;
    private readonly NoticeActions actions;
    private bool reading;
    public bool Reading { get => reading; internal set { if (SetProperty(ref reading,value)) RaiseActions(); } }

    /// <summary>Bind commands to an explicit row, the page's selected notice, or the filtered set.</summary>
    public NoticesViewModel(IStructuredHost host, IDialogService dialogs, IExternalActions? external = null,bool hasPicker=true)
    {
        this.host = host;
        actions = new(this, host, dialogs);
        this.external=external ??= new WpfExternalActions();
        copyPath = path => Command(() => external.CopyText(path));
        this.hasPicker=hasPicker;
        if(hasPicker) PairOptions=Runs.PairOption.For(PairOptions,host.Pairs,Runs.PairOption.All.PairId,includeAll:true);
        Choices = new(() => { Done = null; page = default; OnPropertyChanged(nameof(FilterActive)); Refresh(); });
        ClearFilters = Command(() => { ShowVisible(null); Refresh(); });
        RefreshRead = Command(Refresh);
        // The page after keeps its start until its read succeeds, so a failed read can be tried again.
        NextPage = Bind(_ => { page = (page.Next,page.Next); Refresh(); return Load; }, _ => MorePages);
        // Only Mute follows the item when its listed reason changes.
        Retry = actions.Action(NoticeOffer.Retry, t => host.Call(HostMethods.ItemRetry, new ItemPath(t.PairId,t.Item.Path!,t.Item.Code)));
        Ignore = actions.Action(NoticeOffer.Ignore, t => host.Call(HostMethods.ItemSetIgnored,new SetIgnored(t.PairId,t.Item.Path!,true,t.Item.Code)));
        Mute = actions.Action(NoticeOffer.Mute, t => host.Call(HostMethods.ItemSetIgnored,new SetIgnored(t.PairId,t.Item.Path!,false,t.Item.Code,Mute:true)),set:false);
        Restore = actions.Action(NoticeOffer.Restore, t => host.Call(HostMethods.ItemSetIgnored,new SetIgnored(t.PairId,t.Item.Path!,false,t.Item.Code)));
        SyncAgain=actions.Folder(NoticeOffer.SyncAgain,FolderChangeRow.Both,FolderChangeRow.Synced);
        KeepNotSynced=actions.StateAction(NoticeOffer.KeepNotSynced,FolderStateChange.NotSynced,ClientKey.KeepNotSyncedTitle,ClientKey.NoticeKeepNotSyncedCount,ClientKey.FolderKeepBoth,null);
        Exclude=actions.StateAction(NoticeOffer.Exclude,FolderStateChange.NotSynced,ClientKey.NoticeExclude,ClientKey.NoticeExcludeCount,ClientKey.FolderKeepBoth,actions.Folder(NoticeOffer.Exclude,FolderChangeRow.Synced,FolderChangeRow.Both));
        KeepDropboxOnly=actions.StateAction(NoticeOffer.KeepDropboxOnly,FolderStateChange.DropboxOnly,ClientKey.KeepDropboxOnlyTitle,ClientKey.NoticeKeepDropboxOnlyCount,ClientKey.NoticeKeptDropboxOnly,null);
        Rename = actions.RenameAction(NoticeOffer.Rename,swap:false);
        Swap = actions.RenameAction(NoticeOffer.Swap,swap:true);
        Delete = actions.Action(NoticeOffer.DeleteRefusedVersion, t =>
            dialogs.Confirm(ConfirmRequest.DeletePcFile(NoticeActionDisplay.Delete.Label,t.PairName,t.Item.Path!))
                ? host.Call(HostMethods.ItemDeleteRefusedVersion,new DeleteRefusedVersion(t.PairId,t.Item.Path!,t.Item.Version!)) : null, set:false);
    }

    // The host matches Search on the list, the summaries, the set walks and the set previews alike.
    internal string? HostSearch => Search.Length == 0 ? null : Search;

    /// <summary>Selects visible notices for one pair or all pairs (null) with no search and no filter choice; the caller's one refresh reads them.</summary>
    public void ShowVisible(PairInfo? value)
    {
        Done = null; page = default; pair = value; ignored = false; search = string.Empty; Choices.Clear();
        OnPropertyChanged(nameof(Pair)); OnPropertyChanged(nameof(Ignored)); OnPropertyChanged(nameof(Search));
    }

    /// <summary>Pairs available for filtering.</summary>
    public IReadOnlyList<Runs.PairOption> PairOptions { get; private set; }=[];
    /// <summary>Setting a null, unknown or unchanged pair ID leaves the selection unchanged.</summary>
    public string? SelectedPairId {
        get=>pair?.Definition.Id ?? PairOptions.FirstOrDefault()?.PairId;
        set {
            if(value==null || value==SelectedPairId) return;
            var pairs=host.Pairs;
            if(value==Runs.PairOption.All.PairId) ReadPair(null,pairs);
            else if(pairs.FirstOrDefault(p=>p.Definition.Id==value) is {} next) ReadPair(next,[next]);
        }
    }
    /// <summary>The filter's reason and character choices; as a command parameter, the filtered set.</summary>
    public NoticeChoices Choices { get; }
    public AsyncRelayCommand ClearFilters { get; }
    public AsyncRelayCommand RefreshRead { get; }
    /// <summary>Pair whose current notices are displayed.</summary>
    public PairInfo? Pair { get => pair; set { if (SetProperty(ref pair,value)) Refresh(); } }
    /// <summary>Show ignored notices instead of visible notices.</summary>
    public bool Ignored { get => ignored; set { if (SetProperty(ref ignored,value)) Refresh(); } }
    /// <summary>Filter by path; the host searches the whole filtered set.</summary>
    public string Search { get => search; set { if (SetProperty(ref search,value)) { Done = null; OnPropertyChanged(nameof(FilterActive)); page = default; Refresh(); } } }
    /// <summary>Whether the list has a page after the shown one.</summary>
    public bool MorePages => page.Next != null;
    /// <summary>The shown notices: the page's rows, the pair notice first on the unfiltered list's first page.</summary>
    public IReadOnlyList<ItemInfo> Rows => [.. Roots.Select(r => r.Target.Item)];
    public string? ReadError { get; private set; }
    public bool FilterActive => Search.Length!=0 || Ignored || pair != null && PairOptions.Any(o=>o!=Runs.PairOption.All && o.PairId!=SelectedPairId) || Choices.Filter.Active;
    public string HeaderStatus => ReadError ?? ItemCountLabel;
    internal Func<bool>? IsShown { get; init; }
    /// <summary>Show the bulk loader only in its original scope.</summary>
    public bool IsApplying => actions.Applying && progress != null;
    /// <summary>Acknowledged action results and the pair’s current Home count, when available.</summary>
    public string? ActionText {
        get {
            if (progress is not {} action || action.Id != SelectedPairId) return null;
            return IsShown?.Invoke() != false && host.Pairs.FirstOrDefault(p => p.Definition.Id == action.Id)?.Notices is {} count
                ? ClientText.Format(ClientKey.HomeDetailPair,action.Text,ClientText.Format(ClientKey.NoticeOpenForPair,count)) : action.Text;
        }
    }
    internal (string Id,string Text)? Done {
        get => progress;
        set { progress = value; OnPropertyChanged(nameof(ActionText)); OnPropertyChanged(nameof(IsApplying)); }
    }
    private long SetCount => NoticeOffer.Count(Choices.Filter.Scope);
    public string ItemCountLabel => ReadError != null && Roots.Length == 0 ? string.Empty : ClientText.Format(ClientKey.NoticeItemCount,SetCount);
    public string RetryLabel => Text.DesktopText.Format(NoticeRetryAll,SetCount);
    public string IgnoreLabel => Text.DesktopText.Format(NoticeIgnoreAll,SetCount);
    public string RestoreLabel => Text.DesktopText.Format(NoticeUnhideAll,SetCount);
    internal NoticeRow ToRow(PairInfo owner, ItemInfo item, bool hidden) => new(new(owner.Definition.Id,owner.Definition.Name,
        Offers == null ? item : item with { Actions = [.. item.Actions?.Where(Offers.Contains) ?? []] },hidden),
        OpenPair == null ? null : Command(() => OpenPair(owner.Definition.Id)),this) { CopyPath = copyPath };
    /// <summary>The row actions offered, or null for every action the host lists.</summary>
    internal string[]? Offers { get; init; }
    /// <summary>Opens a row's pair, or null for rows without that action.</summary>
    internal Func<string,Task>? OpenPair { get; init; }
    public IReadOnlyList<NoticeRow> ActivityRows { get; private set; } = [];
    /// <summary>Replace the shown page with the one after it.</summary>
    public AsyncRelayCommand NextPage { get; }
    /// <summary>Capture the list's pair and visibility with its selection.</summary>
    public ItemInfo? Row
    {
        get => Detail?.Target.Item;
        set => Detail = value != null && pair != null ? ToRow(pair, value, Ignored) : null;
    }
    public NoticeRow? Detail
    {
        get => detail;
        set { detail = value; OnPropertyChanged(nameof(Row)); OnPropertyChanged(); RaiseActions(); }
    }
    internal void RaiseActions() { foreach (var command in new[] { Retry, Ignore, Mute, Restore, Exclude, SyncAgain, KeepNotSynced, KeepDropboxOnly, Rename, Swap, Delete }) command?.RaiseCanExecuteChanged(); }
    /// <summary>Retry the item.</summary>
    public AsyncRelayCommand Retry { get; }
    /// <summary>Hide the notice.</summary>
    public AsyncRelayCommand Ignore { get; }
    /// <summary>Hide all notices for this one item until restored.</summary>
    public AsyncRelayCommand Mute { get; }
    /// <summary>Unhide the notice, not the file.</summary>
    public AsyncRelayCommand Restore { get; }
    /// <summary>Open the folder-change confirmation with Not synced selected.</summary>
    public AsyncRelayCommand Exclude { get; }
    public AsyncRelayCommand SyncAgain { get; }
    public AsyncRelayCommand KeepNotSynced { get; }
    /// <summary>Keep the notice's Dropbox item out of this PC, previewed first; refused where the item is also on this PC.</summary>
    public AsyncRelayCommand KeepDropboxOnly { get; }
    /// <summary>Rename the names Windows cannot use in Dropbox, previewed first.</summary>
    public AsyncRelayCommand Rename { get; }
    /// <summary>Replace the characters Windows cannot use in names, previewed first.</summary>
    public AsyncRelayCommand Swap { get; }
    /// <summary>Confirm deletion of the refused version only.</summary>
    public AsyncRelayCommand Delete { get; }

    internal void ShowPreview(NoticeRow[] rows)
    {
        Roots = rows;
        Detail = null;
        ShowRows();
    }

    private void ShowRows() { ActivityRows = Roots; OnPropertyChanged(nameof(ActivityRows)); }
    internal void ShowReadError(string? reason) {
        ReadError=reason == null ? null : ClientText.Format(ClientKey.NoticeRefreshFailed,reason.TrimEnd('.'));
        OnPropertyChanged(nameof(ReadError)); OnPropertyChanged(nameof(ItemCountLabel)); OnPropertyChanged(nameof(HeaderStatus));
    }

    /// <summary>Read current notices for the selection, discarding superseded responses.</summary>
    public void Refresh() {
        if(PreviewPairs==null) { ApplyPairs(true,true); return; }
        // No pairs (null) suspends the preview: nothing is read and the shown rows stay until the view reads again.
        if(PreviewPairs() is not {} owners) return; StopPreview(); var read=generation; reads=new();
        pair=owners.Count==1 ? owners[0] : null;
        Load=NoticePreviewRows.ReadPreview(this,host,owners,read,reads.Token);
    }
    internal void StopPreview() { page = default; ++generation; reads.Cancel(); }
    internal Func<IReadOnlyList<PairInfo>?>? PreviewPairs { get; init; }
    internal string? PreviewSearch { get; set; }
    internal long Generation => generation;

    internal void ApplyPairs(bool shown,bool force=false) {
        if (progress != null) { OnPropertyChanged(nameof(ActionText)); OnPropertyChanged(nameof(IsApplying)); }
        var pairs=host.Pairs;
        var next=pair==null ? null : pairs.FirstOrDefault(p=>p.Definition.Id==SelectedPairId) ?? pairs.FirstOrDefault();
        var options=hasPicker ? Runs.PairOption.For(PairOptions,pairs,next?.Definition.Id ?? Runs.PairOption.All.PairId,includeAll:true) : PairOptions;
        if(!ReferenceEquals(options,PairOptions)) {
            PairOptions=options; OnPropertyChanged(nameof(PairOptions)); OnPropertyChanged(nameof(SelectedPairId)); OnPropertyChanged(nameof(FilterActive));
        }
        IReadOnlyCollection<PairInfo> selected=next==null ? pairs : [next];
        if(shown && (force || reads.IsCancellationRequested || owners.Count!=selected.Count || owners.Zip(selected).Any(x=>
            !PairDef.SameValues(x.First.Definition,x.Second.Definition) || x.First.Notices!=x.Second.Notices))) ReadPair(next,selected);
    }
    private void ReadPair(PairInfo? nextPair,IReadOnlyCollection<PairInfo> selected) {
        var next=(nextPair?.Definition.Id ?? PairOptions.FirstOrDefault()?.PairId,Ignored);
        if (actions.Applying && scope == next) return;
        var read = Interlocked.Increment(ref generation);
        pair=nextPair; OnPropertyChanged(nameof(Pair)); OnPropertyChanged(nameof(SelectedPairId));
        bool changed=!owners.Select(p=>p.Definition.Id).SequenceEqual(selected.Select(p=>p.Definition.Id));
        owners=selected;
        if(scope!=next || changed) { Done=null; scope=next; Row=null; page=default; Choices.Clear(); Roots=[]; ReadError=null; OnPropertyChanged(nameof(ReadError)); OnPropertyChanged(nameof(Rows)); ShowRows(); }
        OnPropertyChanged(nameof(FilterActive));
        reads.Cancel(); reads = new();
        Reading = owners.Count!=0;
        Load = Task.WhenAll(ReadFailedSaves(read,reads.Token), Reading ? ReadNotices(Ignored,read,reads.Token) : Task.CompletedTask);
    }
    // The reason summary (counts and actions per reason), the chosen names reason's character summary, then the one page; all match Search.
    private async Task ReadNotices(bool hidden,long read,CancellationToken ct)
    {
        try
        {
            var query = Choices.Filter.Page(string.Empty,hidden,null,HostSearch);
            var selected=owners; var start=page.After; var characters=Choices.Filter.ReadsCharacters;
            var result = await Task.Run(() => NoticeQuery.Page(host,selected,query,hidden,characters,start,ct),ct);
            if (read != generation) return;
            if (result.Error != null) { ShowReadError(result.Error); return; }
            Choices.Show(result.Reasons,result.Parts);
            Roots = [.. result.Rows.Select(row => ToRow(row.Owner,row.Item,hidden))];
            page.Next = result.Next; ReadError = null;
            ShowRows(); RaiseActions(); NextPage.RaiseCanExecuteChanged();
            foreach (var name in new[] { nameof(ReadError), nameof(Rows), nameof(ItemCountLabel), nameof(HeaderStatus), nameof(MorePages), nameof(FilterActive), nameof(RetryLabel), nameof(IgnoreLabel), nameof(RestoreLabel) }) OnPropertyChanged(name);
        }
        catch (Exception) { if (read == generation && !ct.IsCancellationRequested) ShowReadError(ClientText.Get(ClientKey.NoticeUnreadable)); }
        finally { if (read == generation) Reading=false; }
    }
}
