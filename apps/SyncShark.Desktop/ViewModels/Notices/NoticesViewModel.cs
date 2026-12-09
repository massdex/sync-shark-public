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
    private readonly IDialogService dialogs;
    private PairInfo? pair;
    private bool rebinding;
    private NoticeRow? detail;
    private readonly Func<string, AsyncRelayCommand> copyPath;
    private (string? Id,bool Hidden) scope;
    private bool ignored;
    private string search = string.Empty, output = string.Empty;
    private string? groupBy;
    // Ungrouped, the one page shown: where it starts and where the page after it starts.
    private (string? After,string? Next) flat;
    private string? progress;
    private long generation;
    private CancellationTokenSource pageRead = new();
    private object[] roots = [];
    // The one expanded group, by key, and the After its shown page was read from.
    private (string Key,string? After)? open;
    internal Task Load { get; private set; } = Task.CompletedTask;
    private bool applyingGroup;
    private bool reading;
    public bool Reading { get => reading; private set => SetProperty(ref reading,value); }

    /// <summary>Bind commands to an explicit row or the page's selected notice.</summary>
    public NoticesViewModel(IStructuredHost host, IDialogService dialogs, IExternalActions? external = null)
    {
        this.host = host; this.dialogs = dialogs;
        external ??= new WpfExternalActions();
        copyPath = path => Command(() => external.CopyText(path));
        Pairs = host.Pairs;
        pair = Pairs.FirstOrDefault();
        ClearFilters = Command(() => { ShowVisible(Pairs.FirstOrDefault()); flat = default; Refresh(); });
        RefreshRead = Command(Refresh);
        ToggleGroup = Command<NoticeGroup>(group => {
            var opened = Open;
            open = opened == group ? null : (group.Key,null);
            opened?.Show([],null);
            ShowRows();
            if (open != null) Load = ReadPage(group,null);
        });
        // The expanded group's next page, or with no group the ungrouped list's next page.
        NextPage = Bind(parameter => { if (parameter is NoticeGroup g) return Load = ReadPage(g,g.Next); flat = (flat.Next,null); Refresh(); return Load; },
            parameter => parameter is NoticeGroup g ? g.Next != null && g.Expanded : MorePages);
        // The listed reason goes with every row action, so a row whose notice changed meanwhile is left alone.
        Retry = Action(CanRetry, t => host.Call("item.retry", new ItemPath(t.PairId,t.Item.Path!,t.Item.Code)), group => group.CanRetry);
        Ignore = Action(CanIgnore, t => host.Call("item.setIgnored",new SetIgnored(t.PairId,t.Item.Path!,true,t.Item.Code)), group => group.CanIgnore);
        Restore = Action(CanRestore, t => host.Call("item.setIgnored",new SetIgnored(t.PairId,t.Item.Path!,false,t.Item.Code)), group => group.CanRestore);
        // The row's Save box with its first-sync choices; its Preview and Confirm carry the notice, so the host admits the row as it does a group.
        AsyncRelayCommand Folder(string word,FolderChangeRow.Option from,FolderChangeRow.Option to) => Bind(async parameter=>{
            if(Target(parameter) is not {} t || await FolderSave.Confirm(host,dialogs,t.PairId,[new(t.Item.Path!,from,to)],t.Item.Code) is not {} reply) return;
            Output=Result(t.PairName,reply); if(reply.IsOk()) Refresh();
        },parameter=>Target(parameter) is { Hidden:false, Item.Path:{Length:>0} } t && Allows(t,word));
        SyncAgain=Folder("syncAgain",FolderChangeRow.Both,FolderChangeRow.Synced);
        KeepNotSynced=StateAction("keepNotSynced",FolderStateChange.NotSynced,"KeepNotSynced","NoticeKeepNotSyncedCount","FolderKeepBoth",null);
        Exclude=StateAction("exclude",FolderStateChange.NotSynced,"NoticeExclude","NoticeExcludeCount","FolderKeepBoth",Folder("exclude",FolderChangeRow.Synced,FolderChangeRow.Both));
        KeepDropboxOnly=StateAction("keepDropboxOnly",FolderStateChange.DropboxOnly,"NoticeKeepDropboxOnly","NoticeKeepDropboxOnlyCount","NoticeKeptDropboxOnly",null);
        Rename = RenameAction("rename",swap:false);
        Swap = RenameAction("swap",swap:true);
        Delete = Action(t => !t.Hidden && Allows(t,"deleteRefusedVersion") && !string.IsNullOrEmpty(t.Item.Version), t =>
            dialogs.Confirm(ConfirmRequest.DeletePcFile(t.PairName,t.Item.Path!))
                ? host.Call("item.deleteRefusedVersion",new DeleteRefusedVersion(t.PairId,t.Item.Path!,t.Item.Version!)) : null);
    }

    internal static bool Allows(NoticeTarget target,string action) => target.Item.Actions?.Contains(action) == true;
    internal static bool CanRetry(NoticeTarget target) => Allows(target,"retry");
    internal static bool CanIgnore(NoticeTarget target) => !target.Hidden && Allows(target,"ignore");
    internal static bool CanRestore(NoticeTarget target) => target.Hidden && Allows(target,"restore");
    private NoticeTarget? Target(object? parameter) => parameter is null ? Detail?.Target : parameter as NoticeTarget;
    private AsyncRelayCommand Action(Func<NoticeTarget,bool> allowed, Func<NoticeTarget,Task<ApiResult>?> send, Func<NoticeGroup,bool>? bulk = null) => Bind(async parameter =>
    {
        if (parameter is NoticeGroup group)
        {
            // The ticked rows of the shown page, otherwise the whole group read one page at a time; one host call per row.
            var ticked = group.Ticked; var total = ticked.Length != 0 ? ticked.Length : group.Target.Item.Count ?? 0;
            IProgress<int> shown = new Progress<int>(done => { if (applyingGroup) Done = Text.DesktopText.Format("NoticeGroupProgress",done,total); });
            applyingGroup = true;
            // A whole-group walk holds the page it reads, not the shown one: the open page and its pending read go, and the closing refresh shows it again.
            if (ticked.Length == 0) { pageRead.Cancel(); Open?.Show([],null); ShowRows(); }
            var whole = Query(group,null,null); // the group as chosen now; a grouping change meanwhile does not change it
            try {
                Output = await Task.Run(async () => {
                    int tried = 0, failures = 0; string? firstFailure = null, last = null;
                    void Count(string text,bool ok) { tried++; last = text; if (!ok) { failures++; firstFailure ??= text; } shown.Report(tried); }
                    async Task One(NoticeTarget t) { var result = await send(t)!; Count(HostOutcomeText.ForPair(t.PairName,result),result.IsOk()); }
                    if (ticked.Length != 0) foreach (var t in ticked) await One(t);
                    else for (string? after = null; ; ) {
                        var reply = await host.Call("item.list",whole with { After = after });
                        if (!reply.IsOk() || HostOutcomeText.Data<Page<ItemInfo>>(reply) is not {} page) { Count(HostOutcomeText.ForPair(group.Target.PairName,ReadFailure(reply)),false); break; }
                        foreach (var item in page.Items) await One(group.Target with { Item = item });
                        if ((after = page.Next) == null) break;
                    }
                    return failures == 0 ? last ?? string.Empty : Text.DesktopText.Format("NoticeGroupFailed",failures,tried,firstFailure);
                });
            } finally { applyingGroup = false; Done = null; Refresh(); }
            return;
        }
        if (Target(parameter) is not {} target || send(target) is not {} pending) return;
        var reply = await pending;
        if (reply.IsOk()) Refresh();
        Output = HostOutcomeText.ForPair(target.PairName,reply);
    }, parameter => parameter is NoticeGroup g ? !applyingGroup && bulk?.Invoke(g) == true : Target(parameter) is {} target && !string.IsNullOrEmpty(target.Item.Path) && allowed(target));

    // The text of a notice Save's Confirm reply: how many were done, or the first row not done and why.
    private static string Result(string pairName,ApiResult reply) => reply.IsOk() && HostOutcomeText.Data<NoticeActionResult>(reply) is {} result
        ? result.FirstNotDone is {} first ? Text.DesktopText.Format("NoticeGroupFailed",result.Counts.Sum(c => c.Value) - result.Counts.GetValueOrDefault(NoticeActionResult.Done),result.Counts.Sum(c => c.Value),FolderSave.Refusal(first))
            : Text.DesktopText.Format("NoticeStateDone",result.Counts.GetValueOrDefault(NoticeActionResult.Done))
        : HostOutcomeText.ForPair(pairName,reply);

    // Rename in Dropbox and Swap character: the ticked rows, otherwise the whole group, or one row; one shared preview, then one Confirm of
    // the lines it admitted. Swap replaces the part of its Character group.
    private AsyncRelayCommand RenameAction(string word, bool swap) => Bind(async parameter =>
    {
        var group = parameter as NoticeGroup;
        NoticeTarget[] targets = group == null ? Target(parameter) is {} one ? [one] : [] : group.Ticked;
        if ((group?.Target ?? targets.FirstOrDefault()) is not {} owner) return;
        var part = swap ? (group ?? Open)?.Part : null;
        var form = new RenameForm(host,targets.Length != 0 ? new(owner.PairId,[.. targets.Select(t => new RenameLine(t.Item.Path!,t.Item.Code!))],true,Part:part)
            : new(owner.PairId,[],true,GroupBy,group!.Key,Part:part));
        await form.Preview();
        if (form.TooMany) { Output = Text.DesktopText.Get("NoticeSelectFewer"); return; }
        if (form.Lines.Length == 0) { Output = form.ErrorMessage ?? Text.DesktopText.Get("NoticeChanged"); return; }
        if (!dialogs.ConfirmRename(form) || !form.Ready) return;
        ApiResult reply;
        try { reply = await Task.Run(() => host.Call("item.rename",form.Confirm())); }
        catch (InvalidDataException) { Output = Text.DesktopText.Get("NoticeSelectFewer"); return; }
        Output = reply.IsOk() && HostOutcomeText.Data<NoticeActionResult>(reply) is {} result
            ? result.FirstNotDone is {} first ? Text.DesktopText.Format("NoticeGroupFailed",result.Counts.Sum(c => c.Value) - result.Counts.GetValueOrDefault(NoticeActionResult.Done),result.Counts.Sum(c => c.Value),RenameForm.OutcomeText(first))
                : Text.DesktopText.Format("RenameDoneCount",result.Counts.GetValueOrDefault(NoticeActionResult.Done))
            : HostOutcomeText.ForPair(owner.PairName,reply);
        Refresh();
    }, parameter => parameter is NoticeGroup g ? !applyingGroup && Allows(g.Target,word) : Target(parameter) is { Hidden:false, Item.Path:{Length:>0} } t && Allows(t,word) && (!swap || Open?.Part != null));

    /// <summary>Selects one pair's visible notices with no search; the caller's one refresh reads them.</summary>
    public void ShowVisible(PairInfo? value)
    {
        pair = value; ignored = false; search = string.Empty;
        OnPropertyChanged(nameof(Pair)); OnPropertyChanged(nameof(Ignored)); OnPropertyChanged(nameof(Search));
    }

    // A Save on notices: the ticked rows, otherwise the whole group, or one row without its own command; one Preview, then one Confirm of the previewed rows.
    private AsyncRelayCommand StateAction(string word, string state, string titleKey, string confirmKey, string resultKey, AsyncRelayCommand? row) => Bind(async parameter =>
    {
        if (parameter is not NoticeGroup && row != null) { await row.ExecuteAsync(parameter); return; }
        var group = parameter as NoticeGroup;
        NoticeTarget[] targets = group == null ? Target(parameter) is {} one ? [one] : [] : group.Ticked;
        if ((group?.Target ?? targets.FirstOrDefault()) is not {} owner) return;
        var notice = group?.Part != null ? nameof(TextKey.FailNameForbidden) : owner.Item.Code!; var fewer = Text.DesktopText.Get("NoticeSelectFewer");
        string Explain(string outcome) => FolderSave.Refusal(outcome) ?? Text.DesktopText.Get(resultKey);
        async Task<ApiResult?> Send(SetExclusion input) { try { return await Task.Run(() => host.Call("pair.setExclusion",input)); } catch (InvalidDataException) { return null; } } // A request over the frame is refused before sending.
        var reply = await Send(targets.Length != 0 ? new(owner.PairId,[.. targets.Select(t => new FolderStateChange(t.Item.Path!,state,Notice:notice))],true)
            : new(owner.PairId,[],true,GroupBy,group!.Key,state));
        if (reply == null || reply.Status == ApiResult.Unrepresentable || reply.IsOk() && HostOutcomeText.Data<Page<FolderStateOutcome>>(reply) is { Next: not null }) { Output = fewer; return; }
        if (!reply.IsOk() || HostOutcomeText.Data<Page<FolderStateOutcome>>(reply) is not {} preview) { Output = HostOutcomeText.ForPair(owner.PairName,reply); return; }
        var lines = string.Join(Environment.NewLine,preview.Items.GroupBy(o => Explain(o.Outcome)).Select(g => Text.DesktopText.Format("NoticePreviewLine",g.Count(),g.Key)));
        var admitted = preview.Items.Where(o => o.Outcome != NoticeActionResult.Changed && o.Outcome != NoticeActionResult.OnPc).ToArray();
        if (admitted.Length == 0) { Output = lines; return; }
        if (!dialogs.Confirm(new(Text.DesktopText.Get(titleKey),lines,Text.DesktopText.Format(confirmKey,admitted.Length),Text.DesktopText.Get("CancelSafe"),false))) return;
        reply = await Send(new(owner.PairId,[.. admitted.Select(o => new FolderStateChange(o.Path,state,Notice:notice,Outcome:o.Outcome))]));
        if (reply == null) { Output = fewer; return; }
        Output = Result(owner.PairName,reply);
        Refresh();
    }, parameter => parameter is NoticeGroup g ? !applyingGroup && Allows(g.Target,word) : row?.CanExecute(parameter) ?? Target(parameter) is { Hidden:false, Item.Path:{Length:>0} } t && Allows(t,word));

    /// <summary>Pairs available for filtering.</summary>
    public IReadOnlyCollection<PairInfo> Pairs { get; private set; }
    /// <summary>Pair whose current notices are displayed.</summary>
    public AsyncRelayCommand ClearFilters { get; }
    public AsyncRelayCommand RefreshRead { get; }
    public PairInfo? Pair { get => pair; set { if (!rebinding && SetProperty(ref pair,value)) Refresh(); } }
    /// <summary>Show ignored notices instead of visible notices.</summary>
    public bool Ignored { get => ignored; set { if (SetProperty(ref ignored,value)) Refresh(); } }
    /// <summary>Filter the shown page's rows (the host does not search an ungrouped list), or the expanded group's rows through the host, by path; group counts are never filtered.</summary>
    public string Search { get => search; set { if (SetProperty(ref search,value)) { OnPropertyChanged(nameof(FilterActive)); if (Open is {} group) { open = (group.Key,null); Load = ReadPage(group,null); } else ShowRows(); } } }
    /// <summary>How the host groups notices: not at all (null, the default), by reason, or by the character Windows cannot use.</summary>
    public string? GroupBy { get => groupBy; set { if (SetProperty(ref groupBy,value)) { open = null; flat = default; Refresh(); } } }
    /// <summary>Whether the ungrouped list has a page after the shown one.</summary>
    public bool MorePages => GroupBy == null && flat.Next != null;
    /// <summary>The pair notice and the group rows the host returned.</summary>
    public IReadOnlyList<ItemInfo> Rows { get; private set; } = [];
    public string? ReadError { get; private set; }
    public bool FilterActive => Search.Length!=0 || Ignored || Pair != Pairs.FirstOrDefault();
    public string HeaderStatus => ReadError ?? progress ?? ItemCountLabel;
    private string? Done { set { progress = value; OnPropertyChanged(nameof(HeaderStatus)); } }
    public string ItemCountLabel => ReadError != null && Rows.Count == 0 ? string.Empty : Text.DesktopText.Format("NoticeItemCount",Rows.Sum(r => r.Count ?? 1));
    private NoticeRow ToRow(PairInfo owner, ItemInfo item, bool hidden, NoticeGroup? group = null) => new(new(owner.Definition.Id,owner.Definition.Name,item,hidden),null,this) { CopyPath = copyPath, Group = group };
    public IReadOnlyList<object> ActivityRows { get; private set; } = [];
    public AsyncRelayCommand ToggleGroup { get; }
    /// <summary>Replace the expanded group's page with the one after it.</summary>
    public AsyncRelayCommand NextPage { get; }
    internal bool IsExpanded(NoticeGroup group) => open?.Key == group.Key && roots.Contains(group);
    private NoticeGroup? Open => open is {} o ? roots.OfType<NoticeGroup>().FirstOrDefault(g => g.Key == o.Key) : null;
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
            foreach (var command in new[] { Retry, Ignore, Restore, Exclude, SyncAgain, KeepNotSynced, KeepDropboxOnly, Rename, Swap, Delete }) command.RaiseCanExecuteChanged();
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
    /// <summary>Keep the notice's Dropbox item out of this PC, previewed first; refused where the item is also on this PC.</summary>
    public AsyncRelayCommand KeepDropboxOnly { get; }
    /// <summary>Rename the names Windows cannot use in Dropbox, previewed first.</summary>
    public AsyncRelayCommand Rename { get; }
    /// <summary>Replace one refused part in the names of a Character group, previewed first.</summary>
    public AsyncRelayCommand Swap { get; }
    /// <summary>Confirm deletion of the refused version only.</summary>
    public AsyncRelayCommand Delete { get; }

    private void ShowRows()
    {
        // Ungrouped, the host does not search, so Search filters the shown page here.
        var shown = GroupBy != null || Search.Length == 0 ? roots : [.. roots.Where(r => r is NoticeRow { Target.Item: var i } &&
            (i.Path?.Contains(Search,StringComparison.OrdinalIgnoreCase) == true || i.Text?.Contains(Search,StringComparison.OrdinalIgnoreCase) == true))];
        ActivityRows = Open is not {} opened ? shown : shown.SelectMany(row => row == opened ? opened.Members.Prepend<object>(opened) : [row]).ToArray();
        OnPropertyChanged(nameof(ActivityRows));
    }
    private ItemList Query(NoticeGroup group,string? after,string? search) =>
        new(group.Target.PairId,group.Target.Hidden ? ItemList.Ignored : ItemList.Notices,after,GroupBy:GroupBy,Group:group.Key,Search:search);
    /// <summary>Show one page of the expanded group, starting after the given key; a newer read cancels this one.</summary>
    private async Task ReadPage(NoticeGroup group,string? after,IEnumerable<string>? keep = null)
    {
        if (applyingGroup) return;
        pageRead.Cancel(); var read = pageRead = new(); var owner = pair;
        var query = Query(group,after,Search.Length == 0 ? null : Search);
        try {
            var reply = await Task.Run(() => host.Call("item.list",query,read.Token));
            if (read.IsCancellationRequested || owner == null || !IsExpanded(group)) return;
            if (!reply.IsOk() || HostOutcomeText.Data<Page<ItemInfo>>(reply) is not {} page) { ShowReadError(ReadFailure(reply)); return; }
            open = (group.Key,after);
            group.Show(page.Items.Select(i => ToRow(owner,i,group.Target.Hidden,group)),page.Next,keep);
            ShowRows(); ShowReadError(null);
        }
        catch (Exception) { if (!read.IsCancellationRequested) ShowReadError(Text.DesktopText.Get("NoticeUnreadable")); }
    }
    private static string ReadFailure(ApiResult reply) => reply.Reason ?? Text.DesktopText.Get(reply.Status switch {
        ApiResult.NotRunning => "ConnectionNotRunningTitle", ApiResult.NotTrusted => "ConnectionNotTrustedTitle",
        ApiResult.Unsupported => "ConnectionIncompatibleTitle", ApiResult.NotReady or ApiResult.Unavailable => "ConnectionNoAnswerTitle",
        _ => "NoticeUnreadable"
    });
    private void ShowReadError(string? reason) {
        ReadError=reason == null ? null : Text.DesktopText.Format("NoticeRefreshFailed",reason.TrimEnd('.'));
        OnPropertyChanged(nameof(ReadError)); OnPropertyChanged(nameof(ItemCountLabel)); OnPropertyChanged(nameof(HeaderStatus));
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
        if(scope!=next) { scope=next; Row=null; open=null; flat=default; Rows=[]; roots=[]; ReadError=null; OnPropertyChanged(nameof(ReadError)); OnPropertyChanged(nameof(Rows)); ShowRows(); }
        Reading = pair != null;
        if (pair != null) Load = ReadNotices(pair.Definition.Id,Ignored,read);
    }
    private async Task ReadNotices(string id,bool hidden,long read)
    {
        try
        {
            // Grouped, every group row is read; ungrouped, one page of notices, like an expanded group.
            var grouping = GroupBy; var from = grouping == null ? flat.After : null;
            var result = await Task.Run(async () => {
                var rows = new List<ItemInfo>(); string? after = from;
                do {
                    if (read != Interlocked.Read(ref generation)) return (rows, error: (string?)null, after);
                    var reply = await host.Call("item.list",new ItemList(id,hidden ? ItemList.Ignored : ItemList.Notices,after,GroupBy:grouping));
                    if (!reply.IsOk() || HostOutcomeText.Data<Page<ItemInfo>>(reply) is not {} page) return (rows, error: ReadFailure(reply), after);
                    rows.AddRange(page.Items); after = page.Next;
                } while (after != null && grouping != null);
                return (rows, error: (string?)null, after);
            });
            if (read != generation) return;
            if (result.error != null) { ShowReadError(result.error); return; }
            if (pair is not {} owner) return;
            var shown = Open;
            Rows = result.rows; ReadError = null; if (grouping == null) flat.Next = result.after;
            roots = [.. Rows.Select(i => i.Count == null ? ToRow(owner,i,hidden) : (object)new NoticeGroup(new(owner.Definition.Id,owner.Definition.Name,i,hidden),this))];
            // The expanded group stays expanded on the same page, with its ticks, while the host still lists it.
            if (Open is {} reopened && open is {} o) await ReadPage(reopened,o.After,shown?.TickedPaths.ToArray());
            else open = null;
            ShowRows();
            OnPropertyChanged(nameof(ReadError)); OnPropertyChanged(nameof(Rows)); OnPropertyChanged(nameof(ItemCountLabel)); OnPropertyChanged(nameof(HeaderStatus)); OnPropertyChanged(nameof(MorePages)); NextPage.RaiseCanExecuteChanged();
        }
        catch (Exception) { if (read == generation) ShowReadError(Text.DesktopText.Get("NoticeUnreadable")); }

        finally { if (read == generation) Reading=false; }
    }
}
