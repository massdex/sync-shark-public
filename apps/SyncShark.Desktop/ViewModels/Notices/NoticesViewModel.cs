using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>The owning pair and item returned by a current-notices query.</summary>
public sealed record NoticeTarget(string PairId, string PairName, ItemInfo Item, bool Hidden);

/// <summary>The selected pair's current notices as one flat list, one row per notice, narrowed by the filter; actions act on one row, or,
/// given <see cref="Choices"/>, on the whole filtered set.</summary>
public sealed partial class NoticesViewModel : ViewModelBase
{
    private readonly IStructuredHost host;
    private readonly IDialogService dialogs;
    private PairInfo? pair;
    private readonly bool hasPicker;
    private NoticeRow? detail;
    private readonly Func<string, AsyncRelayCommand> copyPath;
    private (string? Id,bool Hidden) scope;
    private bool ignored;
    private string search = string.Empty;
    // The one page shown: where it starts and where the page after it starts.
    private (string? After,string? Next) page;
    private string? progress;
    private long generation;
    private CancellationTokenSource reads = new();
    private NoticeRow[] roots = [];
    private const string NoticeRetryAll = nameof(NoticeRetryAll);
    private const string NoticeIgnoreAll = nameof(NoticeIgnoreAll);
    private const string NoticeUnhideAll = nameof(NoticeUnhideAll);
    internal Task Load { get; private set; } = Task.CompletedTask;
    private bool applying;
    private bool reading;
    public bool Reading { get => reading; private set { if (SetProperty(ref reading,value)) RaiseActions(); } }

    /// <summary>Bind commands to an explicit row, the page's selected notice, or the filtered set.</summary>
    public NoticesViewModel(IStructuredHost host, IDialogService dialogs, IExternalActions? external = null,bool hasPicker=true)
    {
        this.host = host; this.dialogs = dialogs;
        this.external=external ??= new WpfExternalActions();
        copyPath = path => Command(() => external.CopyText(path));
        this.hasPicker=hasPicker; var pairs=host.Pairs;
        pair=pairs.FirstOrDefault(); if(hasPicker) PairOptions=Runs.PairOption.For(PairOptions,pairs,SelectedPairId);
        Choices = new(() => { page = default; OnPropertyChanged(nameof(FilterActive)); Refresh(); });
        ClearFilters = Command(() => { ShowVisible(host.Pairs.FirstOrDefault()); page = default; Refresh(); });
        RefreshRead = Command(Refresh);
        // The page after keeps its start until its read succeeds, so a failed read can be tried again.
        NextPage = Bind(_ => { page = (page.Next,page.Next); Refresh(); return Load; }, _ => MorePages);
        // The listed reason goes with every row action, so a row whose notice changed meanwhile is left alone.
        Retry = Action(NoticeOffer.Retry, t => host.Call(HostMethods.ItemRetry, new ItemPath(t.PairId,t.Item.Path!,t.Item.Code)));
        Ignore = Action(NoticeOffer.Ignore, t => host.Call(HostMethods.ItemSetIgnored,new SetIgnored(t.PairId,t.Item.Path!,true,t.Item.Code)));
        Restore = Action(NoticeOffer.Restore, t => host.Call(HostMethods.ItemSetIgnored,new SetIgnored(t.PairId,t.Item.Path!,false,t.Item.Code)));
        // The row's Save box with its first-sync choices; its Preview and Confirm carry the notice, so the host admits the row as it does a set.
        AsyncRelayCommand Folder(string word,FolderChangeRow.Option from,FolderChangeRow.Option to) => Bind(async parameter=>{
            if(Target(parameter) is not {} t || await FolderSave.Confirm(host,dialogs,t.PairId,[new(t.Item.Path!,from,to)],t.Item.Code) is not {} reply) return;
            ErrorMessage=Result(t.PairName,reply,rename:false); if(reply.IsOk()) Refresh();
        },parameter=>RowAllows(parameter,word));
        SyncAgain=Folder(NoticeOffer.SyncAgain,FolderChangeRow.Both,FolderChangeRow.Synced);
        KeepNotSynced=StateAction(NoticeOffer.KeepNotSynced,FolderStateChange.NotSynced,ClientKey.KeepNotSyncedTitle,ClientKey.NoticeKeepNotSyncedCount,ClientKey.FolderKeepBoth,null);
        Exclude=StateAction(NoticeOffer.Exclude,FolderStateChange.NotSynced,ClientKey.NoticeExclude,ClientKey.NoticeExcludeCount,ClientKey.FolderKeepBoth,Folder(NoticeOffer.Exclude,FolderChangeRow.Synced,FolderChangeRow.Both));
        KeepDropboxOnly=StateAction(NoticeOffer.KeepDropboxOnly,FolderStateChange.DropboxOnly,ClientKey.KeepDropboxOnlyTitle,ClientKey.NoticeKeepDropboxOnlyCount,ClientKey.NoticeKeptDropboxOnly,null);
        Rename = RenameAction(NoticeOffer.Rename,swap:false);
        Swap = RenameAction(NoticeOffer.Swap,swap:true);
        Delete = Action(NoticeOffer.DeleteRefusedVersion, t =>
            dialogs.Confirm(ConfirmRequest.DeletePcFile(NoticeActionDisplay.Delete.Label,t.PairName,t.Item.Path!))
                ? host.Call(HostMethods.ItemDeleteRefusedVersion,new DeleteRefusedVersion(t.PairId,t.Item.Path!,t.Item.Version!)) : null, set:false);
    }

    private NoticeTarget? Target(object? parameter) => parameter is null ? Detail?.Target : parameter as NoticeTarget;
    private bool RowAllows(object? parameter,string word) => Target(parameter) is {} t && NoticeOffer.Row(t.Item,t.Hidden,word);
    // Summaries still loading or failed for the current filter are not the filtered set.
    private bool Settled => !applying && !Reading && ReadError == null;
    private bool SetAllows(string word) => Settled && NoticeOffer.Set(Choices.Filter.Scope,word);
    // The host matches Search on the list, the summaries, the set walks and the set previews alike.
    private string? HostSearch => Search.Length == 0 ? null : Search;
    private bool OneGroupAllows(string word) => Settled && NoticeOffer.OneSet(Choices.Filter.Scope,word);
    private static NoticeTarget SetTarget(PairInfo owner,ItemInfo item,bool hidden) => new(owner.Definition.Id,owner.Definition.Name,item,hidden);

    private AsyncRelayCommand Action(string word, Func<NoticeTarget,Task<ApiResult>?> send, bool set = true) => Bind(async parameter =>
    {
        if (parameter is NoticeChoices chosen)
        {
            // The whole filtered set, each summary's rows read one page at a time; one host call per row.
            if (pair is not {} owner) return;
            var hidden = Ignored; var scope = chosen.Filter.Scope; var total = NoticeOffer.Count(scope);
            var walks = scope.Select(summary => chosen.Filter.SetPage(owner.Definition.Id,hidden,summary,HostSearch)).ToArray();
            IProgress<int> shown = new Progress<int>(done => { if (applying) Done = ClientText.Format(ClientKey.NoticeGroupProgress,done,total); });
            applying = true; RaiseActions();
            try {
                ErrorMessage = await Task.Run(async () => {
                    int tried = 0, failures = 0; string? firstFailure = null;
                    void Count(string? error) { tried++; if (error != null) { failures++; firstFailure ??= error; } shown.Report(tried); }
                    foreach (var walk in walks)
                        for (var query = walk; ; ) {
                            var (rows,next,error) = await Read(host,query,whole:false);
                            if (error != null) { Count(HostOutcomeText.ForPair(owner.Definition.Name,error)); break; }
                            foreach (var item in rows) { var result = await send(SetTarget(owner,item,hidden))!; Count(HostOutcomeText.Failure(owner.Definition.Name,result)); }
                            if (next == null) break;
                            query = query with { After = next };
                        }
                    return failures == 0 ? null : ClientText.Format(ClientKey.NoticeGroupFailed,failures,tried,firstFailure);
                });
            } finally { applying = false; Done = null; Refresh(); }
            return;
        }
        if (Target(parameter) is not {} target || send(target) is not {} pending) return;
        var reply = await pending;
        if (reply.IsOk()) Refresh();
        ErrorMessage = HostOutcomeText.Failure(target.PairName,reply);
    }, parameter => parameter is NoticeChoices ? set && SetAllows(word) : RowAllows(parameter,word));

    // An accepted Confirm can still report refused rows.
    private static string? Result(string pairName,ApiResult reply,bool rename) => reply.IsOk() && HostOutcomeText.Data<NoticeActionResult>(reply) is { FirstNotDone: not null } result
        ? NoticePreview.Result(result,rename,Text.DesktopText.Device) : HostOutcomeText.Failure(pairName,reply);
    // The filtered set's one summary as a target of the shown pair, or one row.
    private (ItemInfo? Set,NoticeTarget? Owner) Targets(object? parameter) => parameter is NoticeChoices { Filter.Scope: [var one] } && pair is {} owner
        ? (one,SetTarget(owner,one,Ignored)) : (null,Target(parameter));

    // Rename in Dropbox and Swap character: the filtered set, or one row. The small box opens at once and its first preview fills it; Confirm
    // sends the lines the last preview admitted. Swap replaces the chosen character, or with none chosen every character Windows refuses.
    private AsyncRelayCommand RenameAction(string word, bool swap) => Bind(async parameter =>
    {
        var (set,found) = Targets(parameter);
        if (found is not {} owner) return;
        var form = new RenameForm(host,set == null ? new(owner.PairId,[new RenameLine(owner.Item.Path!,owner.Item.Code!)],true,Part:swap ? Choices.Filter.Part : null)
            : Choices.Filter.SetRename(owner.PairId,set,swap,HostSearch),swap);
        form.Edited();
        if (!dialogs.ConfirmRename(form)) return;
        await form.Previewing;
        if (!form.Ready) return;
        ApiResult reply;
        try { reply = await Task.Run(() => host.Call(HostMethods.For<ItemRename>(),form.Confirm())); }
        catch (InvalidDataException) { ErrorMessage = ClientText.Get(ClientKey.NoticeSelectFewer); return; }
        ErrorMessage = Result(owner.PairName,reply,rename:true);
        Refresh();
    }, parameter => parameter is NoticeChoices ? OneGroupAllows(word) : RowAllows(parameter,word));

    /// <summary>Selects one pair's visible notices with no search and no filter choice; the caller's one refresh reads them.</summary>
    public void ShowVisible(PairInfo? value)
    {
        pair = value; ignored = false; search = string.Empty; Choices.Clear();
        OnPropertyChanged(nameof(Pair)); OnPropertyChanged(nameof(Ignored)); OnPropertyChanged(nameof(Search));
    }

    // A Save on notices: the filtered set, or one row without its own command; one Preview, then one Confirm of the previewed rows.
    private AsyncRelayCommand StateAction(string word, string state, ClientKey titleKey, ClientKey confirmKey, ClientKey resultKey, AsyncRelayCommand? row) => Bind(async parameter =>
    {
        if (parameter is not NoticeChoices && row != null) { await row.ExecuteAsync(parameter); return; }
        var (set,found) = Targets(parameter);
        if (found is not {} owner) return;
        var notice = set != null ? Choices.Filter.Notice(set) : owner.Item.Code!; var fewer = ClientText.Get(ClientKey.NoticeSelectFewer);
        async Task<ApiResult?> Send(SetExclusion input) { try { return await Task.Run(() => host.Call(HostMethods.PairSetExclusion,input)); } catch (InvalidDataException) { return null; } } // A request over the frame is refused before sending.
        var reply = await Send(set == null ? new(owner.PairId,[new FolderStateChange(owner.Item.Path!,state,Notice:notice)],true)
            : Choices.Filter.SetPreview(owner.PairId,set,state,HostSearch));
        if (reply == null || NoticePreview.TooLarge(reply,reply.IsOk() ? HostOutcomeText.Data<Page<FolderStateOutcome>>(reply) : null)) { ErrorMessage = fewer; return; }
        if (!reply.IsOk()) { ErrorMessage = HostOutcomeText.ForPair(owner.PairName,reply); return; }
        if (HostOutcomeText.Data<Page<FolderStateOutcome>>(reply) is not {} preview) { ErrorMessage = ClientText.Get(ClientKey.NoticeUnreadable); return; }
        var lines = NoticePreview.Lines(preview.Items,resultKey.ToString(),Text.DesktopText.Device);
        var admitted = NoticePreview.Admitted(preview.Items,Text.DesktopText.Device);
        if (admitted.Length == 0) { ErrorMessage = lines; return; }
        if (!dialogs.Confirm(new(ClientText.Get(titleKey),lines,ClientText.Format(confirmKey,admitted.Length),ClientText.Get(ClientKey.CancelSafe),false))) return;
        reply = await Send(FolderChangeBatch.Batch(owner.PairId,admitted.Select(o => (o.Path,state,(string?)null,(string?)null)),notice,FolderChangeBatch.Outcomes(admitted)));
        if (reply == null) { ErrorMessage = fewer; return; }
        ErrorMessage = Result(owner.PairName,reply,rename:false);
        Refresh();
    }, parameter => parameter is NoticeChoices ? OneGroupAllows(word) : row?.CanExecute(parameter) ?? RowAllows(parameter,word));

    /// <summary>Pairs available for filtering.</summary>
    public IReadOnlyList<Runs.PairOption> PairOptions { get; private set; }=[];
    /// <summary>Setting a null, unknown or unchanged pair ID leaves the selection unchanged.</summary>
    public string? SelectedPairId {
        get=>pair?.Definition.Id;
        set { if(value!=null && value!=SelectedPairId && host.Pairs.FirstOrDefault(p=>p.Definition.Id==value) is {} next) ReadPair(next); }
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
    public string Search { get => search; set { if (SetProperty(ref search,value)) { OnPropertyChanged(nameof(FilterActive)); page = default; Refresh(); } } }
    /// <summary>Whether the list has a page after the shown one.</summary>
    public bool MorePages => page.Next != null;
    /// <summary>The shown notices: the page's rows, the pair notice first on the unfiltered list's first page.</summary>
    public IReadOnlyList<ItemInfo> Rows => [.. roots.Select(r => r.Target.Item)];
    public string? ReadError { get; private set; }
    public bool FilterActive => Search.Length!=0 || Ignored || SelectedPairId != PairOptions.FirstOrDefault()?.PairId || Choices.Filter.Active;
    public string HeaderStatus => ReadError ?? progress ?? ItemCountLabel;
    private string? Done { set { progress = value; OnPropertyChanged(nameof(HeaderStatus)); } }
    private long SetCount => NoticeOffer.Count(Choices.Filter.Scope);
    public string ItemCountLabel => ReadError != null && roots.Length == 0 ? string.Empty : ClientText.Format(ClientKey.NoticeItemCount,SetCount);
    public string RetryLabel => Text.DesktopText.Format(NoticeRetryAll,SetCount);
    public string IgnoreLabel => Text.DesktopText.Format(NoticeIgnoreAll,SetCount);
    public string RestoreLabel => Text.DesktopText.Format(NoticeUnhideAll,SetCount);
    private NoticeRow ToRow(PairInfo owner, ItemInfo item, bool hidden) => new(new(owner.Definition.Id,owner.Definition.Name,
        Offers == null ? item : item with { Actions = [.. item.Actions?.Where(Offers.Contains) ?? []] },hidden),
        OpenPair == null ? null : Command(() => OpenPair(owner.Definition.Id)),this) { CopyPath = copyPath };
    /// <summary>The row actions offered, or null for every action the host lists.</summary>
    internal string[]? Offers { get; init; }
    /// <summary>Opens a row's pair, or null for rows without that action.</summary>
    internal Func<string,Task>? OpenPair { get; init; }
    public IReadOnlyList<NoticeRow> ActivityRows { get; private set; } = [];
    /// <summary>Replace the shown page with the one after it.</summary>
    public AsyncRelayCommand NextPage { get; }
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
        set { detail = value; OnPropertyChanged(nameof(Row)); OnPropertyChanged(); RaiseActions(); }
    }
    private void RaiseActions() { foreach (var command in new[] { Retry, Ignore, Restore, Exclude, SyncAgain, KeepNotSynced, KeepDropboxOnly, Rename, Swap, Delete }) command?.RaiseCanExecuteChanged(); }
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
    /// <summary>Keep the notice's Dropbox item out of this PC, previewed first; refused where the item is also on this PC.</summary>
    public AsyncRelayCommand KeepDropboxOnly { get; }
    /// <summary>Rename the names Windows cannot use in Dropbox, previewed first.</summary>
    public AsyncRelayCommand Rename { get; }
    /// <summary>Replace the characters Windows cannot use in names, previewed first.</summary>
    public AsyncRelayCommand Swap { get; }
    /// <summary>Confirm deletion of the refused version only.</summary>
    public AsyncRelayCommand Delete { get; }

    private void ShowRows() { ActivityRows = roots; OnPropertyChanged(nameof(ActivityRows)); }
    internal static string ReadFailure(ApiResult reply) => reply.ShownReason() ?? ClientText.Get(reply.Status switch {
        ApiResult.NotRunning => ClientKey.ConnectionNotRunningTitle, ApiResult.NotTrusted => ClientKey.ConnectionNotTrustedTitle,
        ApiResult.Unsupported => ClientKey.ConnectionIncompatibleTitle, ApiResult.NotReady or ApiResult.Unavailable => ClientKey.ConnectionNoAnswerTitle,
        _ => ClientKey.NoticeUnreadable
    });
    private void ShowReadError(string? reason) {
        ReadError=reason == null ? null : ClientText.Format(ClientKey.NoticeRefreshFailed,reason.TrimEnd('.'));
        OnPropertyChanged(nameof(ReadError)); OnPropertyChanged(nameof(ItemCountLabel)); OnPropertyChanged(nameof(HeaderStatus));
    }

    /// <summary>Read current notices for this pair, discarding superseded responses.</summary>
    public void Refresh() {
        if(PreviewPairs==null) { ApplyPairs(true,true); return; }
        // No pairs (null) suspends the preview: nothing is read and the shown rows stay until the view reads again.
        if(PreviewPairs() is not {} owners) return; StopPreview(); var read=generation; reads=new();
        pair=owners.Count==1 ? owners[0] : null;
        Load=ReadPreview(owners,read,reads.Token);
    }
    internal void StopPreview() { ++generation; reads.Cancel(); }
    internal Func<IReadOnlyList<PairInfo>?>? PreviewPairs { get; init; }
    private string? previewSearch;
    // Rows of the same search stay until their pair's page replaces them, so a refresh never blanks the list and a slow pair holds up no other;
    // a pair no longer admitted (PreviewPairs is empty while the view is hidden or unusable), or another search's rows, leave at once.
    private async Task ReadPreview(IReadOnlyList<PairInfo> owners,long read,CancellationToken ct) {
        Reading=true; ShowReadError(null);
        Dictionary<string,NoticeRow[]> kept=previewSearch==HostSearch ? roots.GroupBy(r=>r.Target.PairId).ToDictionary(g=>g.Key,g=>g.ToArray()) : new();
        previewSearch=HostSearch;
        var parts=owners.Select(o=>kept.GetValueOrDefault(o.Definition.Id) ?? []).ToArray();
        void Show() { roots=[..parts.SelectMany(p=>p)]; Detail=null; ShowRows(); }
        if(roots.Length!=parts.Sum(p=>p.Length)) Show();
        string? error=null;
        async Task ReadOne(int at) {
            IReadOnlyList<ItemInfo> items=[]; string? failed=null;
            try { var page=await Read(host,Choices.Filter.Page(owners[at].Definition.Id,false,null,HostSearch),false,ct); items=page.Rows; failed=page.Error; }
            catch(Exception) when(!ct.IsCancellationRequested) {failed=ClientText.Get(ClientKey.NoticeUnreadable);}
            error??=failed;
            if(read!=generation) return;
            // A failed read keeps the pair's shown rows until a complete reply replaces them.
            if(failed!=null && parts[at].Length!=0) return;
            var next=items.Select(i=>ToRow(owners[at],i,false)).ToArray();
            // An unchanged page keeps the shown rows, so the list is published only when this pair's rows change.
            if(next.Length==parts[at].Length && next.Zip(parts[at]).All(x=>Same(x.First.Target,x.Second.Target))) return;
            parts[at]=next; Show();
        }
        try { await Task.WhenAll(owners.Select((_,at)=>ReadOne(at))); }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) {return;}
        if(read!=generation) return;
        ShowReadError(error); Reading=false;
    }
    private static bool Same(NoticeTarget a,NoticeTarget b) => a with { Item=b.Item } == b && a.Item with { Actions=null } == b.Item with { Actions=null } && (a.Item.Actions ?? []).SequenceEqual(b.Item.Actions ?? []);
    internal void ApplyPairs(bool shown,bool force=false) {
        var pairs=host.Pairs;
        var next=pairs.FirstOrDefault(p=>p.Definition.Id==SelectedPairId) ?? pairs.FirstOrDefault();
        var options=hasPicker ? Runs.PairOption.For(PairOptions,pairs,next?.Definition.Id) : PairOptions;
        if(!ReferenceEquals(options,PairOptions)) {
            PairOptions=options; OnPropertyChanged(nameof(PairOptions)); OnPropertyChanged(nameof(SelectedPairId)); OnPropertyChanged(nameof(FilterActive));
        }
        if(shown && (force || !PairDef.SameValues(pair?.Definition,next?.Definition) || pair?.Notices!=next?.Notices)) ReadPair(next);
    }
    private void ReadPair(PairInfo? nextPair) {
        if (applying && scope == (nextPair?.Definition.Id,Ignored)) return;
        var read = Interlocked.Increment(ref generation);
        pair=nextPair; OnPropertyChanged(nameof(Pair)); OnPropertyChanged(nameof(SelectedPairId));
        var next=(pair?.Definition.Id,Ignored);
        if(scope!=next) { scope=next; Row=null; page=default; Choices.Clear(); roots=[]; ReadError=null; OnPropertyChanged(nameof(ReadError)); OnPropertyChanged(nameof(Rows)); ShowRows(); }
        OnPropertyChanged(nameof(FilterActive));
        reads.Cancel(); reads = new();
        Reading = pair != null;
        Load = Task.WhenAll(ReadFailedSaves(read,reads.Token), pair == null ? Task.CompletedTask : ReadNotices(pair.Definition.Id,Ignored,read,reads.Token));
    }
    /// <summary>One notices query's first page as decoded, or with <paramref name="whole"/> every page gathered; a failed read says why.</summary>
    internal static async Task<(IReadOnlyList<ItemInfo> Rows,string? Next,string? Error)> Read(IStructuredHost host,ItemList query,bool whole,CancellationToken ct = default)
    {
        List<ItemInfo>? gathered = null;
        for (;;) {
            var reply = await host.Call(HostMethods.For<ItemList>(),query,ct);
            if (!reply.IsOk() || HostOutcomeText.Data<Page<ItemInfo>>(reply) is not {} listed) return ([],null,ReadFailure(reply));
            if (!whole || listed.Next == null && gathered == null) return (listed.Items,listed.Next,null);
            (gathered ??= []).AddRange(listed.Items);
            if (listed.Next == null) return (gathered,null,null);
            query = query with { After = listed.Next };
        }
    }
    // The reason summary (counts and actions per reason), the chosen names reason's character summary, then the one page; all match Search.
    private async Task ReadNotices(string id,bool hidden,long read,CancellationToken ct)
    {
        try
        {
            var search = HostSearch;
            var (summary, characters, shown) = (NoticeFilter.Summary(id,hidden,search), Choices.Filter.ReadsCharacters ? NoticeFilter.CharacterSummary(id,hidden,search) : null, Choices.Filter.Page(id,hidden,page.After,search));
            var result = await Task.Run(async () => {
                var none = (Rows: (IReadOnlyList<ItemInfo>)[], Next: (string?)null, Error: (string?)null);
                var reasons = await Read(host,summary,true,ct);
                var parts = reasons.Error == null && characters != null ? await Read(host,characters,true,ct) : none;
                var rows = reasons.Error == null && parts.Error == null ? await Read(host,shown,false,ct) : none;
                return (reasons, parts, rows, error: reasons.Error ?? parts.Error ?? rows.Error);
            },ct);
            if (read != generation) return;
            if (result.error != null) { ShowReadError(result.error); return; }
            if (pair is not {} owner) return;
            Choices.Show([.. result.reasons.Rows], NoticeFilter.WindowsParts(result.parts.Rows));
            roots = [.. result.rows.Rows.Select(i => ToRow(owner,i,hidden))];
            page.Next = result.rows.Next; ReadError = null;
            ShowRows(); RaiseActions(); NextPage.RaiseCanExecuteChanged();
            foreach (var name in new[] { nameof(ReadError), nameof(Rows), nameof(ItemCountLabel), nameof(HeaderStatus), nameof(MorePages), nameof(FilterActive), nameof(RetryLabel), nameof(IgnoreLabel), nameof(RestoreLabel) }) OnPropertyChanged(name);
        }
        catch (Exception) { if (read == generation && !ct.IsCancellationRequested) ShowReadError(ClientText.Get(ClientKey.NoticeUnreadable)); }
        finally { if (read == generation) Reading=false; }
    }
}
