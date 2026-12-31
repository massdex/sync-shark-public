using SyncShark.Core.Contracts;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using LogFiles = SyncShark.Cli.Shared.LogFiles;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>Current notices for the selected pairs as one flat list, one row per notice, narrowed by the filter; actions act on one row, or,
/// given <see cref="Choices"/>, on the whole filtered set.</summary>
public sealed partial class NoticesViewModel : ViewModelBase
{
    private readonly IStructuredHost host;
    private PairInfo? pair;
    /// <summary>The window's choice of device; the notices of another one are only looked at.</summary>
    public Runs.DeviceChoice? Devices { get; init => field = value?.OnLoading(() => OnPropertyChanged(nameof(EmptyText))); }
    internal bool Away => Devices?.Away==true;
    /// <summary>The error of this device's actions; one that comes while another device is shown is told after the return.</summary>
    public new string? ErrorMessage { get => Away ? null : base.ErrorMessage; internal set => base.ErrorMessage = value; }
    /// <summary>How many rows one page holds.</summary>
    internal int PageLength { get; }
    private readonly bool hasPicker;
    private readonly Connections.ConnectionsViewModel? accounts;
    /// <summary>Readable account names keyed by connection id, from the pair account directory.</summary>
    public IReadOnlyDictionary<string,string>? AccountNames => accounts?.PairNames;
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
    internal Task Load { get; private set; } = Task.CompletedTask;
    internal readonly NoticeActions actions;
    private bool reading;
    public bool Reading { get => reading; internal set { if (SetProperty(ref reading,value)) RaiseActions(); } }

    /// <summary>Bind commands to an explicit row, the page's selected notice, or the filtered set.</summary>
    public NoticesViewModel(IStructuredHost host, IDialogService dialogs, IExternalActions external,bool hasPicker=true,Connections.ConnectionsViewModel? accounts=null,EngineSettings? settings=null)
    {
        this.host = host; this.accounts=accounts; PageLength=(settings ?? SettingsParser.Load()).StoragePageSize;
        if(accounts!=null) accounts.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(accounts.PairNames)) OnPropertyChanged(nameof(AccountNames)); };
        actions = new(this, host, dialogs);
        this.external=external;
        copyPath = path => Command(() => external.CopyText(path));
        this.hasPicker=hasPicker;
        if(hasPicker) PairOptions=PairOption.For(PairOptions,host.Pairs,PairOption.All.PairId,includeAll:true);
        Choices = new(() => { Done = null; page = default; OnPropertyChanged(nameof(FilterActive)); Narrow(); }, () => Devices?.Chosen?.Word ?? Text.DesktopText.Device);
        ClearFilters = Command(() => { ShowVisible(null); Narrow(); });
        RefreshRead = Command(() => { LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, ClientKey.Retry.ToString()); Refresh(); });
        // The page after keeps its start until its read succeeds, so a failed read can be tried again.
        NextPage = Bind(_ => { LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(ClientKey.NoticeNextPage)); page = (page.Next,page.Next); Narrow(); return Load; }, _ => MorePages);
        // Only Mute follows the item when its listed reason changes.
        Retry = actions.Action(NoticeOffer.Retry, t => host.Call(HostMethods.ItemRetry, new ItemPath(t.PairId,t.Item.Path!,t.Item.Code)));
        Ignore = actions.Action(NoticeOffer.Ignore, t => host.Call(HostMethods.ItemSetIgnored,new SetIgnored(t.PairId,t.Item.Path!,true,t.Item.Code)));
        Mute = actions.Action(NoticeOffer.Mute, t => host.Call(HostMethods.ItemSetIgnored,new SetIgnored(t.PairId,t.Item.Path!,false,t.Item.Code,Mute:true)),set:false);
        Restore = actions.Action(NoticeOffer.Restore, t => host.Call(HostMethods.ItemSetIgnored,new SetIgnored(t.PairId,t.Item.Path!,false,t.Item.Code)));
        SyncAgain=actions.Folder(NoticeOffer.SyncAgain,FolderChangeRow.Both,FolderChangeRow.Synced);
        KeepNotSynced=actions.StateAction(NoticeAction.KeepNotSynced,ClientKey.NoticeKeepNotSyncedCount,null);
        Exclude=actions.StateAction(NoticeAction.Exclude,ClientKey.NoticeExcludeCount,actions.Folder(NoticeOffer.Exclude,FolderChangeRow.Synced,FolderChangeRow.Both));
        KeepDropboxOnly=actions.StateAction(NoticeAction.KeepDropboxOnly,ClientKey.NoticeKeepDropboxOnlyCount,null);
        KeepRoots = actions.Roots(reset:false);
        ResetRoots = actions.Roots(reset:true);
        Rename = actions.RenameAction(NoticeOffer.Rename,swap:false);
        Swap = actions.RenameAction(NoticeOffer.Swap,swap:true);
        AsyncRelayCommand Version(string word, string method) => actions.Action(word, t => host.Call(method,new ItemPath(t.PairId,t.Item.Path!,t.Item.Code)),set:false);
        UseThisVersion = Version(NoticeOffer.UseThisVersion,HostMethods.ItemUseThisVersion);
        ChooseDevice = Version(NoticeOffer.ChooseDevice,HostMethods.ItemChooseDevice);
        ChooseDropbox = Version(NoticeOffer.ChooseDropbox,HostMethods.ItemChooseDropbox);
        Delete = actions.Action(NoticeOffer.DeleteRefusedVersion, t =>
            dialogs.Confirm(ConfirmRequest.DeletePcFile(NoticeActionDisplay.Delete.Label,t.PairName,FullPath(t)))
                ? host.Call(HostMethods.ItemDeleteRefusedVersion,new DeleteRefusedVersion(t.PairId,t.Item.Path!,t.Item.Version!)) : null, set:false);
        SetActions = [.. NoticeActionDisplay.Set.Select(a => new NoticeButton(a, this, Choices))];
    }

    // A pair that is gone has no folder to name; the host then refuses the action.
    private string FullPath(NoticeTarget target) => host.Pairs.FirstOrDefault(p=>p.Definition.Id==target.PairId) is {} owner
        ? PathNames.NormalizeLocalPath(Path.Combine(owner.Definition.LocalRoot,target.Item.Path!)) : target.Item.Path!;

    // The host matches Search on the list, the summaries, the set walks and the set previews alike.
    internal string? HostSearch => Search.Length == 0 ? null : Search;

    /// <summary>Selects visible notices for one pair or all pairs (null) with no search and no filter choice; the caller's one refresh reads them.</summary>
    public void ShowVisible(PairInfo? value)
    {
        Done = null; page = default; pair = value; ignored = false; search = string.Empty; Choices.Clear();
        OnPropertyChanged(nameof(Pair)); OnPropertyChanged(nameof(Ignored)); OnPropertyChanged(nameof(Search));
    }

    /// <summary>Empties the page for another device's notices, whose pairs can have the same IDs.</summary>
    internal void Clear(bool leaves) {
        if (leaves) ClearError();
        OnPropertyChanged(nameof(ErrorMessage)); ShowVisible(null); StopPreview(); ForgetSaves(); ShowReadError(null); ShowPreview([]);
        scope = default; owners = []; Reading = false;
        OnPropertyChanged(nameof(HasIgnored));
    }
    /// <summary>Whether ignored notices can be shown; a report holds none.</summary>
    public bool HasIgnored => !Away;

    /// <summary>Pairs available for filtering.</summary>
    public IReadOnlyList<PairOption> PairOptions { get; private set; }=[];
    /// <summary>Setting a null, unknown or unchanged pair ID leaves the selection unchanged.</summary>
    public string? SelectedPairId {
        get=>pair?.Definition.Id ?? PairOptions.FirstOrDefault()?.PairId;
        set {
            if(value==null || value==SelectedPairId) return;
            var pairs=host.Pairs;
            if(value==PairOption.All.PairId) ReadPair(null,pairs,saves:false);
            else if(pairs.FirstOrDefault(p=>p.Definition.Id==value) is {} next) ReadPair(next,[next],saves:false);
        }
    }
    /// <summary>The filter's reason and character choices; as a command parameter, the filtered set.</summary>
    public NoticeChoices Choices { get; }
    public AsyncRelayCommand ClearFilters { get; }
    public AsyncRelayCommand RefreshRead { get; }
    /// <summary>Pair whose current notices are displayed.</summary>
    public PairInfo? Pair { get => pair; set { if (SetProperty(ref pair,value)) Refresh(); } }
    /// <summary>Show ignored notices instead of visible notices.</summary>
    public bool Ignored { get => ignored; set { if (SetProperty(ref ignored,value)) Narrow(); } }
    /// <summary>Filter by path; the host searches the whole filtered set.</summary>
    public string Search { get => search; set { if (SetProperty(ref search,value)) { Done = null; OnPropertyChanged(nameof(FilterActive)); page = default; Narrow(); } } }
    /// <summary>Whether the list has a page after the shown one.</summary>
    public bool MorePages => page.Next != null;
    public string? ReadError { get; private set; }
    public bool FilterActive => Search.Length!=0 || Ignored || pair != null && PairOptions.Any(o=>o!=PairOption.All && o.PairId!=SelectedPairId) || Choices.Filter.Active;
    public string HeaderStatus => ReadError ?? PreviewNote?.Title ?? (Away && Devices!.LastReport==null ? EmptyText : ItemCountLabel);
    /// <summary>What the empty list says; a filter can hide its rows.</summary>
    public string EmptyText => Devices?.EmptyText(NoRows) ?? ClientText.Get(NoRows);
    private ClientKey NoRows => FilterActive ? ClientKey.NoticesNoMatch : ClientKey.EmptyNotices;
    // How much of the selection the report holds, whatever the filter shows of it.
    private NoticeRow? PreviewNote {
        get {
            var reported = Devices?.Reported.Where(p => pair == null || p.Definition.Id == pair.Definition.Id).ToArray() ?? [];
            var first = Devices?.LastReport?.Values.Where(p => pair == null || p.Id == pair.Definition.Id).Sum(p => p.Preview.Count) ?? 0;
            return PairStateMapper.NoticeCount(reported) is { } total && total > first ? new(new(string.Empty,string.Empty,new(null),false),null) { Note = ClientText.Format(ClientKey.DevicePreview,first,total) } : null;
        }
    }
    internal Func<bool>? IsShown { get; init; }
    /// <summary>Show the bulk loader only in its original scope.</summary>
    public bool IsApplying => !Away && actions.Applying && progress != null;
    /// <summary>Acknowledged action results and the pair’s current Home count, when available.</summary>
    public string? ActionText {
        get {
            if (Away || progress is not {} action || action.Id != SelectedPairId) return null;
            return IsShown?.Invoke() != false && host.Pairs.FirstOrDefault(p => p.Definition.Id == action.Id)?.Notices is {} count
                ? ClientText.Format(ClientKey.HomeDetailPair,action.Text,count==1 ? ClientText.Get(ClientKey.OneCurrentNotice) : ClientText.Format(ClientKey.NoticeOpenForPair,count)) : action.Text;
        }
    }
    internal (string Id,string Text)? Done {
        get => progress;
        set { progress = value; OnPropertyChanged(nameof(ActionText)); OnPropertyChanged(nameof(IsApplying)); }
    }
    /// <summary>The title row's actions on the filtered set.</summary>
    public IReadOnlyList<NoticeButton> SetActions { get; }
    public string ItemCountLabel => ReadError != null && Roots.Length == 0 ? string.Empty : ClientText.Format(ClientKey.NoticeItemCount,NoticeOffer.Count(Choices.Filter.Scope));
    internal NoticeRow ToRow(PairInfo owner, ItemInfo item, bool hidden) => new(new(owner.Definition.Id,owner.Definition.Name,
        Offers == null ? item : item with { Actions = [.. item.Actions?.Where(Offers.Contains) ?? []] },hidden),
        Away || OpenPair == null ? null : Command(() => OpenPair(owner.Definition.Id)),Away ? null : this) {
        Service = ClientText.Service(owner.Definition),
        // An item under a name Windows refuses is only in Dropbox, so its path opens its folder there; Google Drive has no address by path.
        PathLink = Away ? null : item.Code != nameof(TextKey.FailNameForbidden) || OnDrive(owner) ? copyPath : path => Command(() =>
            external.OpenLink(DropboxFolderLink.Build(PathNames.Parent(PathNames.RootedDropboxPath(owner.Definition.RemoteRoot,path))))) };
    private static bool OnDrive(PairInfo owner) => ClientText.Service(owner.Definition) == ClientKey.GoogleDrive;
    /// <summary>The row actions offered, or null for every action the host lists.</summary>
    internal string[]? Offers { get; init; }
    /// <summary>Opens a row's pair, or null for rows without that action.</summary>
    internal Func<string,Task>? OpenPair { get; init; }
    /// <summary>The shown notices: the page's rows, the pair notice first on the unfiltered list's first page; last, when another device's report holds only the first ones, how many.</summary>
    public IReadOnlyList<NoticeRow> ActivityRows => PreviewNote is {} note ? [.. Roots, note] : Roots;
    /// <summary>Replace the shown page with the one after it.</summary>
    public AsyncRelayCommand NextPage { get; }
    /// <summary>The selected notice, or null.</summary>
    public NoticeRow? Detail
    {
        get => detail;
        set { detail = value?.Note == null ? value : null; OnPropertyChanged(); RaiseActions(); }
    }
    internal void RaiseActions()
    {
        foreach (var command in NoticeActionDisplay.All.Select(a => a.Command(this)).Concat([KeepRoots, ResetRoots])) command?.RaiseCanExecuteChanged();
        foreach (var action in SetActions) action.Changed();
    }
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
    /// <summary>Accept the roots of the notice's own pair and keep its history, confirmed first.</summary>
    public AsyncRelayCommand KeepRoots { get; }
    /// <summary>Accept the roots of the notice's own pair and start a first sync, confirmed first.</summary>
    public AsyncRelayCommand ResetRoots { get; }
    /// <summary>Rename the names Windows cannot use in Dropbox, previewed first.</summary>
    public AsyncRelayCommand Rename { get; }
    /// <summary>Replace the characters Windows cannot use in names, previewed first.</summary>
    public AsyncRelayCommand Swap { get; }
    /// <summary>Put this PC's version, which a conflict replaced, back in place.</summary>
    public AsyncRelayCommand UseThisVersion { get; }
    /// <summary>Queue this PC's version of the waiting file.</summary>
    public AsyncRelayCommand ChooseDevice { get; }
    /// <summary>Queue the cloud's version of the waiting file.</summary>
    public AsyncRelayCommand ChooseDropbox { get; }
    /// <summary>Confirm deletion of the refused version only.</summary>
    public AsyncRelayCommand Delete { get; }

    internal void ShowPreview(NoticeRow[] rows)
    {
        Roots = rows;
        Detail = null;
        OnPropertyChanged(nameof(ActivityRows));
    }

    internal void ShowReadError(string? reason) {
        ReadError=reason == null ? null : RefreshFailed(reason);
        OnPropertyChanged(nameof(ReadError)); OnPropertyChanged(nameof(ItemCountLabel)); OnPropertyChanged(nameof(HeaderStatus));
    }

    internal Task<ApiResult> ReadList(ItemList query,CancellationToken ct) => host.Call(HostMethods.For<ItemList>(),query,ct);
    internal static string ReadFailure(ApiResult reply) => HostOutcomeText.ForPair(null,reply,ClientKey.NoticeUnreadable);
    private static string RefreshFailed(string reason) => ClientText.Format(ClientKey.NoticeRefreshFailed,reason.TrimEnd('.'));

    // A filter or page change reads the notices only: the stopped drives and the preserved saves do not depend on it.
    private void Narrow() { if(PreviewPairs==null) ApplyPairs(true,true,saves:false); else Refresh(); }
    /// <summary>Read current notices for the selection, discarding superseded responses.</summary>
    public void Refresh() {
        if(PreviewPairs==null) { ApplyPairs(true,true); return; }
        // No pairs (null) suspends the preview: nothing is read and the shown rows stay until the view reads again.
        if(PreviewPairs() is not {} owners) return; StopPreview(); var read=generation; reads=new();
        pair=owners.Count==1 ? owners[0] : null;
        if (Away) OnPropertyChanged(nameof(ActivityRows));
        OnPropertyChanged(nameof(EmptyText));
        Load=NoticePreviewRows.ReadPreview(this,owners,read,reads.Token);
    }
    internal void StopPreview() { page = default; ++generation; reads.Cancel(); }
    internal Func<IReadOnlyList<PairInfo>?>? PreviewPairs { get; init; }
    internal string? PreviewSearch { get; set; }
    internal long Generation => generation;

    internal void ApplyPairs(bool shown,bool force=false,bool saves=true) {
        if (progress != null) { OnPropertyChanged(nameof(ActionText)); OnPropertyChanged(nameof(IsApplying)); }
        var pairs=host.Pairs;
        var next=pair==null ? null : pairs.FirstOrDefault(p=>p.Definition.Id==SelectedPairId) ?? pairs.FirstOrDefault();
        var options=hasPicker ? PairOption.For(PairOptions,pairs,next?.Definition.Id ?? PairOption.All.PairId,includeAll:true) : PairOptions;
        if(!ReferenceEquals(options,PairOptions)) {
            PairOptions=options; OnPropertyChanged(nameof(PairOptions)); OnPropertyChanged(nameof(SelectedPairId)); OnPropertyChanged(nameof(FilterActive));
        }
        IReadOnlyCollection<PairInfo> selected=next==null ? pairs : [next];
        if(shown && (force || reads.IsCancellationRequested || owners.Count!=selected.Count || owners.Zip(selected).Any(x=>
            !PairDef.SameValues(x.First.Definition,x.Second.Definition) || x.First.Notices!=x.Second.Notices))) ReadPair(next,selected,saves);
        else RaiseActions(); // A pair can start or stop waiting without a change of its notices.
    }
    private void ReadPair(PairInfo? nextPair,IReadOnlyCollection<PairInfo> selected,bool saves) {
        var next=(nextPair?.Definition.Id ?? PairOptions.FirstOrDefault()?.PairId,Ignored);
        if (!Away && actions.Applying && scope == next) return;
        var read = Interlocked.Increment(ref generation);
        pair=nextPair; OnPropertyChanged(nameof(Pair)); OnPropertyChanged(nameof(SelectedPairId));
        bool changed=!owners.Select(p=>p.Definition.Id).SequenceEqual(selected.Select(p=>p.Definition.Id));
        owners=selected;
        if(scope!=next || changed) { Done=null; scope=next; Detail=null; page=default; Choices.Clear(); Roots=[]; ReadError=null; OnPropertyChanged(nameof(ReadError)); OnPropertyChanged(nameof(ActivityRows)); }
        OnPropertyChanged(nameof(FilterActive));
        reads.Cancel(); reads = new();
        Reading = owners.Count!=0; OnPropertyChanged(nameof(EmptyText)); OnPropertyChanged(nameof(HeaderStatus));
        Load = Task.WhenAll(saves && !Away ? ReadFailedSaves() : Task.CompletedTask, Reading ? ReadNotices(Ignored,read,reads.Token) : Task.CompletedTask);
    }
    // The reason summary (counts and actions per reason), the chosen names reason's character summary, then the one page; all match Search.
    private async Task ReadNotices(bool hidden,long read,CancellationToken ct)
    {
        try
        {
            var query = Choices.Filter.Page(string.Empty,hidden,null,HostSearch);
            var selected=owners; var start=page.After; var characters=Choices.Filter.ReadsCharacters;
            var result = await Task.Run(() => NoticePages.Read(ReadList,selected,query,hidden,characters,start,Away ? int.MaxValue : PageLength,ct),ct); // A report is one preview.
            if (read != generation) return;
            var failure = result.Failed is {} reply ? ReadFailure(reply) : null;
            if (failure != null && result.Rows.Count == 0) { ShowReadError(failure); return; } // Nothing newer to show in place of the rows.
            List<NoticeTarget> Targets(List<(PairInfo Owner,ItemInfo Item)> rows) => rows.ConvertAll(row => new NoticeTarget(row.Owner.Definition.Id,row.Owner.Definition.Name,row.Item,hidden));
            Choices.Show(Targets(result.Reasons),Targets(result.Parts));
            Roots = [.. result.Rows.Select(row => ToRow(row.Owner,row.Item,hidden))];
            page.Next = result.Next; ReadError = failure == null ? null : RefreshFailed(failure);
            RaiseActions(); NextPage.RaiseCanExecuteChanged();
            foreach (var name in new[] { nameof(ActivityRows), nameof(ReadError), nameof(ItemCountLabel), nameof(HeaderStatus), nameof(MorePages), nameof(FilterActive), nameof(EmptyText) }) OnPropertyChanged(name);
        }
        catch (Exception e) { if (read == generation && !ct.IsCancellationRequested) { Report(e); ShowReadError(ClientText.Get(ClientKey.NoticeUnreadable)); } }
        finally { if (read == generation) Reading=false; }
    }
}
