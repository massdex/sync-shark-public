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
    public NoticesViewModel(IStructuredHost host, IDialogService dialogs, IExternalActions? external = null)
    {
        this.host = host; this.dialogs = dialogs;
        external ??= new WpfExternalActions();
        copyPath = path => Command(() => external.CopyText(path));
        Pairs = host.Pairs;
        pair = Pairs.FirstOrDefault();
        Choices = new(() => { page = default; OnPropertyChanged(nameof(FilterActive)); Refresh(); });
        ClearFilters = Command(() => { ShowVisible(Pairs.FirstOrDefault()); page = default; Refresh(); });
        RefreshRead = Command(Refresh);
        // The page after keeps its start until its read succeeds, so a failed read can be tried again.
        NextPage = Bind(_ => { page = (page.Next,page.Next); Refresh(); return Load; }, _ => MorePages);
        // The listed reason goes with every row action, so a row whose notice changed meanwhile is left alone.
        Retry = Action(CanRetry, t => host.Call("item.retry", new ItemPath(t.PairId,t.Item.Path!,t.Item.Code)), "retry");
        Ignore = Action(CanIgnore, t => host.Call("item.setIgnored",new SetIgnored(t.PairId,t.Item.Path!,true,t.Item.Code)), "ignore");
        Restore = Action(CanRestore, t => host.Call("item.setIgnored",new SetIgnored(t.PairId,t.Item.Path!,false,t.Item.Code)), "restore");
        // The row's Save box with its first-sync choices; its Preview and Confirm carry the notice, so the host admits the row as it does a set.
        AsyncRelayCommand Folder(string word,FolderChangeRow.Option from,FolderChangeRow.Option to) => Bind(async parameter=>{
            if(Target(parameter) is not {} t || await FolderSave.Confirm(host,dialogs,t.PairId,[new(t.Item.Path!,from,to)],t.Item.Code) is not {} reply) return;
            Output=Result(t.PairName,reply,rename:false); if(reply.IsOk()) Refresh();
        },parameter=>Target(parameter) is { Hidden:false, Item.Path:{Length:>0} } t && Allows(t,word));
        SyncAgain=Folder("syncAgain",FolderChangeRow.Both,FolderChangeRow.Synced);
        KeepNotSynced=StateAction("keepNotSynced",FolderStateChange.NotSynced,"KeepNotSynced","NoticeKeepNotSyncedCount","FolderKeepBoth",null);
        Exclude=StateAction("exclude",FolderStateChange.NotSynced,"NoticeExclude","NoticeExcludeCount","FolderKeepBoth",Folder("exclude",FolderChangeRow.Synced,FolderChangeRow.Both));
        KeepDropboxOnly=StateAction("keepDropboxOnly",FolderStateChange.DropboxOnly,"NoticeKeepDropboxOnly","NoticeKeepDropboxOnlyCount","NoticeKeptDropboxOnly",null);
        Rename = RenameAction("rename",swap:false);
        Swap = RenameAction("swap",swap:true);
        Delete = Action(t => !t.Hidden && Allows(t,"deleteRefusedVersion") && !string.IsNullOrEmpty(t.Item.Version), t =>
            dialogs.Confirm(ConfirmRequest.DeletePcFile(t.PairName,t.Item.Path!))
                ? host.Call("item.deleteRefusedVersion",new DeleteRefusedVersion(t.PairId,t.Item.Path!,t.Item.Version!)) : null, null);
    }

    internal static bool Allows(NoticeTarget target,string action) => target.Item.Actions?.Contains(action) == true;
    internal static bool CanRetry(NoticeTarget target) => Allows(target,"retry");
    internal static bool CanIgnore(NoticeTarget target) => !target.Hidden && Allows(target,"ignore");
    internal static bool CanRestore(NoticeTarget target) => target.Hidden && Allows(target,"restore");
    private NoticeTarget? Target(object? parameter) => parameter is null ? Detail?.Target : parameter as NoticeTarget;
    // The host offers the action on every notice of the filtered set; summaries still loading or failed for the current filter are not that set.
    private bool SetAllows(string word) => !applying && !Reading && ReadError == null && Choices.Scope is { Length: > 0 } set && set.All(s => s.Actions?.Contains(word) == true);
    // The host matches Search on the list, the summaries, the set walks and the set previews alike.
    private string? HostSearch => Search.Length == 0 ? null : Search;
    // A set action that previews through the host names one host group, so it needs the filtered set to be one summary.
    private bool OneGroupAllows(string word) => Choices.Scope.Length == 1 && SetAllows(word);
    private static NoticeTarget SetTarget(PairInfo owner,ItemInfo item,bool hidden) => new(owner.Definition.Id,owner.Definition.Name,item,hidden);

    private AsyncRelayCommand Action(Func<NoticeTarget,bool> allowed, Func<NoticeTarget,Task<ApiResult>?> send, string? word) => Bind(async parameter =>
    {
        if (parameter is NoticeChoices chosen)
        {
            // The whole filtered set, each summary's rows read one page at a time; one host call per row.
            if (pair is not {} owner) return;
            var hidden = Ignored; var set = chosen.Scope; var groupBy = chosen.GroupBy ?? ItemList.ByReason; var search = HostSearch; var total = set.Sum(s => s.Count ?? 0);
            IProgress<int> shown = new Progress<int>(done => { if (applying) Done = Text.DesktopText.Format("NoticeGroupProgress",done,total); });
            applying = true; RaiseActions();
            try {
                Output = await Task.Run(async () => {
                    int tried = 0, failures = 0; string? firstFailure = null, last = null;
                    void Count(string text,bool ok) { tried++; last = text; if (!ok) { failures++; firstFailure ??= text; } shown.Report(tried); }
                    foreach (var summary in set)
                        for (string? after = null; ; ) {
                            var reply = await host.Call(HostMethods.For<ItemList>(),new ItemList(owner.Definition.Id,hidden ? ItemList.Ignored : ItemList.Notices,after,GroupBy:groupBy,Group:summary.Code,Search:search));
                            if (!reply.IsOk() || HostOutcomeText.Data<Page<ItemInfo>>(reply) is not {} read) { Count(HostOutcomeText.ForPair(owner.Definition.Name,ReadFailure(reply)),false); break; }
                            foreach (var item in read.Items) { var result = await send(SetTarget(owner,item,hidden))!; Count(HostOutcomeText.ForPair(owner.Definition.Name,result),result.IsOk()); }
                            if ((after = read.Next) == null) break;
                        }
                    return failures == 0 ? last ?? string.Empty : Text.DesktopText.Format("NoticeGroupFailed",failures,tried,firstFailure);
                });
            } finally { applying = false; Done = null; Refresh(); }
            return;
        }
        if (Target(parameter) is not {} target || send(target) is not {} pending) return;
        var reply = await pending;
        if (reply.IsOk()) Refresh();
        Output = HostOutcomeText.ForPair(target.PairName,reply);
    }, parameter => parameter is NoticeChoices ? word != null && SetAllows(word) : Target(parameter) is {} target && !string.IsNullOrEmpty(target.Item.Path) && allowed(target));

    // The text of a notice Confirm reply: how many were done, or the first row not done and why.
    private static string Result(string pairName,ApiResult reply,bool rename) {
        if (!reply.IsOk() || HostOutcomeText.Data<NoticeActionResult>(reply) is not {} result) return HostOutcomeText.ForPair(pairName,reply);
        long done = result.Counts.GetValueOrDefault(NoticeActionResult.Done), total = result.Counts.Sum(c => c.Value);
        if (result.FirstNotDone is not {} first) return rename ? Text.DesktopText.Format("RenameDoneCount",done) : Text.DesktopText.Format("NoticeStateDone",done);
        return Text.DesktopText.Format("NoticeGroupFailed",total - done,total,rename ? RenameForm.OutcomeText(first) : FolderSave.Refusal(first));
    }
    // The filtered set's one summary as a target of the shown pair, or one row.
    private (ItemInfo? Set,NoticeTarget? Owner) Targets(object? parameter) => parameter is NoticeChoices { Scope: [var one] } && pair is {} owner
        ? (one,SetTarget(owner,one,Ignored)) : (null,Target(parameter));

    // Rename in Dropbox and Swap character: the filtered set, or one row. The small box opens at once and its first preview fills it; Confirm
    // sends the lines the last preview admitted. Swap replaces the chosen character, or with none chosen every character Windows refuses.
    private AsyncRelayCommand RenameAction(string word, bool swap) => Bind(async parameter =>
    {
        var (set,found) = Targets(parameter);
        if (found is not {} owner) return;
        var part = swap ? Choices.Part : null;
        var form = new RenameForm(host,set == null ? new(owner.PairId,[new RenameLine(owner.Item.Path!,owner.Item.Code!)],true,Part:part)
            : new(owner.PairId,[],true,Choices.GroupBy ?? ItemList.ByReason,set.Code,Part:part,Search:HostSearch),swap);
        form.Edited();
        if (!dialogs.ConfirmRename(form)) return;
        await form.Previewing;
        if (!form.Ready) return;
        ApiResult reply;
        try { reply = await Task.Run(() => host.Call(HostMethods.For<ItemRename>(),form.Confirm())); }
        catch (InvalidDataException) { Output = Text.DesktopText.Get("NoticeSelectFewer"); return; }
        Output = Result(owner.PairName,reply,rename:true);
        Refresh();
    }, parameter => parameter is NoticeChoices ? OneGroupAllows(word) : Target(parameter) is { Hidden:false, Item.Path:{Length:>0} } t && Allows(t,word));

    /// <summary>Selects one pair's visible notices with no search and no filter choice; the caller's one refresh reads them.</summary>
    public void ShowVisible(PairInfo? value)
    {
        pair = value; ignored = false; search = string.Empty; Choices.Clear();
        OnPropertyChanged(nameof(Pair)); OnPropertyChanged(nameof(Ignored)); OnPropertyChanged(nameof(Search));
    }

    // A Save on notices: the filtered set, or one row without its own command; one Preview, then one Confirm of the previewed rows.
    private AsyncRelayCommand StateAction(string word, string state, string titleKey, string confirmKey, string resultKey, AsyncRelayCommand? row) => Bind(async parameter =>
    {
        if (parameter is not NoticeChoices && row != null) { await row.ExecuteAsync(parameter); return; }
        var (set,found) = Targets(parameter);
        if (found is not {} owner) return;
        // A character summary's code is the character; its rows hold the chosen reason.
        var notice = set != null ? Choices.Reason ?? set.Code! : owner.Item.Code!; var fewer = Text.DesktopText.Get("NoticeSelectFewer");
        string Explain(string outcome) => FolderSave.Refusal(outcome) ?? Text.DesktopText.Get(resultKey);
        async Task<ApiResult?> Send(SetExclusion input) { try { return await Task.Run(() => host.Call("pair.setExclusion",input)); } catch (InvalidDataException) { return null; } } // A request over the frame is refused before sending.
        var reply = await Send(set == null ? new(owner.PairId,[new FolderStateChange(owner.Item.Path!,state,Notice:notice)],true)
            : new(owner.PairId,[],true,Choices.GroupBy ?? ItemList.ByReason,set.Code,state,HostSearch));
        if (reply == null || reply.Status == ApiResult.Unrepresentable || reply.IsOk() && HostOutcomeText.Data<Page<FolderStateOutcome>>(reply) is { Next: not null }) { Output = fewer; return; }
        if (!reply.IsOk() || HostOutcomeText.Data<Page<FolderStateOutcome>>(reply) is not {} preview) { Output = HostOutcomeText.ForPair(owner.PairName,reply); return; }
        var lines = string.Join(Environment.NewLine,preview.Items.GroupBy(o => Explain(o.Outcome)).Select(g => Text.DesktopText.Format("NoticePreviewLine",g.Count(),g.Key)));
        var admitted = preview.Items.Where(o => o.Outcome != NoticeActionResult.Changed && o.Outcome != NoticeActionResult.OnPc).ToArray();
        if (admitted.Length == 0) { Output = lines; return; }
        if (!dialogs.Confirm(new(Text.DesktopText.Get(titleKey),lines,Text.DesktopText.Format(confirmKey,admitted.Length),Text.DesktopText.Get("CancelSafe"),false))) return;
        reply = await Send(new(owner.PairId,[.. admitted.Select(o => new FolderStateChange(o.Path,state,Notice:notice,Outcome:o.Outcome))]));
        if (reply == null) { Output = fewer; return; }
        Output = Result(owner.PairName,reply,rename:false);
        Refresh();
    }, parameter => parameter is NoticeChoices ? OneGroupAllows(word) : row?.CanExecute(parameter) ?? Target(parameter) is { Hidden:false, Item.Path:{Length:>0} } t && Allows(t,word));

    /// <summary>Pairs available for filtering.</summary>
    public IReadOnlyCollection<PairInfo> Pairs { get; private set; }
    /// <summary>The filter's reason and character choices; as a command parameter, the filtered set.</summary>
    public NoticeChoices Choices { get; }
    public AsyncRelayCommand ClearFilters { get; }
    public AsyncRelayCommand RefreshRead { get; }
    /// <summary>Pair whose current notices are displayed.</summary>
    public PairInfo? Pair { get => pair; set { if (!rebinding && SetProperty(ref pair,value)) Refresh(); } }
    /// <summary>Show ignored notices instead of visible notices.</summary>
    public bool Ignored { get => ignored; set { if (SetProperty(ref ignored,value)) Refresh(); } }
    /// <summary>Filter by path; the host searches the whole filtered set.</summary>
    public string Search { get => search; set { if (SetProperty(ref search,value)) { OnPropertyChanged(nameof(FilterActive)); page = default; Refresh(); } } }
    /// <summary>Whether the list has a page after the shown one.</summary>
    public bool MorePages => page.Next != null;
    /// <summary>The shown notices: the page's rows, the pair notice first on the unfiltered list's first page.</summary>
    public IReadOnlyList<ItemInfo> Rows => [.. roots.Select(r => r.Target.Item)];
    public string? ReadError { get; private set; }
    public bool FilterActive => Search.Length!=0 || Ignored || Pair != Pairs.FirstOrDefault() || Choices.Active;
    public string HeaderStatus => ReadError ?? progress ?? ItemCountLabel;
    private string? Done { set { progress = value; OnPropertyChanged(nameof(HeaderStatus)); } }
    private long SetCount => Choices.Scope.Sum(s => s.Count ?? 0);
    public string ItemCountLabel => ReadError != null && roots.Length == 0 ? string.Empty : Text.DesktopText.Format("NoticeItemCount",SetCount);
    public string RetryLabel => Text.DesktopText.Format(NoticeRetryAll,SetCount);
    public string IgnoreLabel => Text.DesktopText.Format(NoticeIgnoreAll,SetCount);
    public string RestoreLabel => Text.DesktopText.Format(NoticeUnhideAll,SetCount);
    private NoticeRow ToRow(PairInfo owner, ItemInfo item, bool hidden) => new(new(owner.Definition.Id,owner.Definition.Name,item,hidden),null,this) { CopyPath = copyPath };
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
    /// <summary>Replace the characters Windows cannot use in names, previewed first.</summary>
    public AsyncRelayCommand Swap { get; }
    /// <summary>Confirm deletion of the refused version only.</summary>
    public AsyncRelayCommand Delete { get; }

    private void ShowRows() { ActivityRows = roots; OnPropertyChanged(nameof(ActivityRows)); }
    private static string ReadFailure(ApiResult reply) => reply.ShownReason() ?? Text.DesktopText.Get(reply.Status switch {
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
        if (applying && scope == (nextPair?.Definition.Id,Ignored)) return;
        var read = Interlocked.Increment(ref generation);
        rebinding=true;
        try {
            pair=null; OnPropertyChanged(nameof(Pair));
            OnPropertyChanged(nameof(Pairs));
            pair=nextPair; OnPropertyChanged(nameof(Pair));
        } finally { rebinding=false; }
        var next=(pair?.Definition.Id,Ignored);
        if(scope!=next) { scope=next; Row=null; page=default; Choices.Clear(); roots=[]; ReadError=null; OnPropertyChanged(nameof(ReadError)); OnPropertyChanged(nameof(Rows)); ShowRows(); }
        OnPropertyChanged(nameof(FilterActive));
        reads.Cancel(); reads = new();
        Reading = pair != null;
        if (pair != null) Load = ReadNotices(pair.Definition.Id,Ignored,read,reads.Token);
    }
    // The reason summary (counts and actions per reason), the chosen names reason's character summary, then the one page; all match Search.
    private async Task ReadNotices(string id,bool hidden,long read,CancellationToken ct)
    {
        try
        {
            var view = hidden ? ItemList.Ignored : ItemList.Notices;
            var (reason, groupBy, group, after) = (Choices.Reason, Choices.GroupBy, Choices.Group, page.After);
            var search = HostSearch;
            var result = await Task.Run(async () => {
                async Task<(ItemInfo[] Rows,string? Next,string? Error)> List(ItemList query,bool whole) {
                    var rows = new List<ItemInfo>();
                    for (;;) {
                        var reply = await host.Call(HostMethods.For<ItemList>(),query,ct);
                        if (!reply.IsOk() || HostOutcomeText.Data<Page<ItemInfo>>(reply) is not {} listed) return ([],null,ReadFailure(reply));
                        rows.AddRange(listed.Items);
                        if (!whole || listed.Next == null) return ([.. rows],listed.Next,null);
                        query = query with { After = listed.Next };
                    }
                }
                var none = (Rows: Array.Empty<ItemInfo>(), Next: (string?)null, Error: (string?)null);
                var reasons = await List(new(id,view,GroupBy:ItemList.ByReason,Search:search),true);
                var parts = reasons.Error == null && reason == nameof(TextKey.FailNameForbidden) ? await List(new(id,view,GroupBy:ItemList.ByCharacter,Search:search),true) : none;
                var rows = reasons.Error == null && parts.Error == null ? await List(new(id,view,after,GroupBy:groupBy,Group:group,Search:search),false) : none;
                return (reasons, parts, rows, error: reasons.Error ?? parts.Error ?? rows.Error);
            },ct);
            if (read != generation) return;
            if (result.error != null) { ShowReadError(result.error); return; }
            if (pair is not {} owner) return;
            Choices.Show(result.reasons.Rows, [.. result.parts.Rows.Where(p => p.Code is {} code && global::SyncShark.Core.Contracts.PathNames.IsWindowsPart(code))]);
            roots = [.. result.rows.Rows.Select(i => ToRow(owner,i,hidden))];
            page.Next = result.rows.Next; ReadError = null;
            ShowRows(); RaiseActions(); NextPage.RaiseCanExecuteChanged();
            foreach (var name in new[] { nameof(ReadError), nameof(Rows), nameof(ItemCountLabel), nameof(HeaderStatus), nameof(MorePages), nameof(FilterActive), nameof(RetryLabel), nameof(IgnoreLabel), nameof(RestoreLabel) }) OnPropertyChanged(name);
        }
        catch (Exception) { if (read == generation && !ct.IsCancellationRequested) ShowReadError(Text.DesktopText.Get("NoticeUnreadable")); }
        finally { if (read == generation) Reading=false; }
    }
}
