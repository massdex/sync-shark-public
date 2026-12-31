using SyncShark.Cli.Shared;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

internal sealed class NoticeActions(NoticesViewModel view, IStructuredHost host, IDialogService dialogs)
{
    internal bool Applying { get; private set; }
    private PairDef? Pair(string id) => host.Pairs.FirstOrDefault(p => p.Definition.Id == id)?.Definition;
    private NoticeTarget? Target(object? parameter) => parameter is null ? view.Detail?.Target : parameter as NoticeTarget;
    private bool RowAllows(object? parameter,string word) => !Applying && Target(parameter) is {} t && NoticeOffer.Row(t.Item,t.Hidden,word) && Runnable(word)(t);
    // Only Retry waits for its pair. A pair that is gone does not hold it back; the host then refuses the action.
    // The pairs are read once for all the notices that the answer is asked about.
    internal Func<NoticeTarget,bool> Runnable(string word)
    {
        if (word != NoticeOffer.Retry) return _ => true;
        var waiting = host.Pairs.Where(p => !PairStateMapper.CanRetry(p)).Select(p => p.Definition.Id).ToHashSet();
        return target => !waiting.Contains(target.PairId);
    }
    // Summaries still loading or failed for the current filter are not the filtered set.
    private bool Settled => !Applying && !view.Reading && view.ReadError == null;
    private bool SetOffers(string word) => Settled && NoticeOffer.Set([.. view.Choices.Scope.Select(t=>t.Item)],word);
    private bool SetAllows(string word) => SetOffers(word) && view.Choices.Scope.Any(Runnable(word));
    /// <summary>Whether the filtered set offers the action and no pair of it can run it now.</summary>
    internal bool SetWaits(string word) => SetOffers(word) && !SetAllows(word);
    private bool OneGroupAllows(string word) => Settled && view.Choices.Scope is [var target] && NoticeOffer.OneSet([target.Item],word);

    internal AsyncRelayCommand Action(string word, Func<NoticeTarget,Task<ApiResult>?> send, bool set = true) => Bind(async (parameter,clicked) =>
    {
        if (parameter is NoticeChoices chosen)
        {
            if (view.SelectedPairId is not {} id) return;
            var pages = chosen.Scope.Where(Runnable(word)).Select(t => chosen.Filter.SetPage(t.PairId,t.Hidden,t.Item,view.HostSearch)).ToArray();
            var (method,label,done) = word == NoticeOffer.Retry ? (HostMethods.ItemRetry,NoticeActionDisplay.Retry.Label,ClientKey.NoticeRetryQueued)
                : word == NoticeOffer.Ignore ? (HostMethods.ItemSetIgnored,NoticeActionDisplay.Ignore.Label,ClientKey.NoticeIgnored)
                : (HostMethods.ItemSetIgnored,NoticeActionDisplay.Restore.Label,ClientKey.NoticeRestored);
            await ApplySet(clicked,id,method,label,done,() => Task.FromResult<object[]>(pages));
            return;
        }
        view.Done = null; var shown = view.SelectedPairId;
        if (Target(parameter) is not {} target || send(target) is not {} pending) return;
        var service = word == NoticeOffer.UseThisVersion && Pair(target.PairId) is {} owner ? ClientText.Service(owner) : ClientKey.Dropbox;
        var reply = await pending;
        Tell(clicked,Failure(target.PairName,reply));
        // Only where it was clicked: another selection has its own number of notices.
        if (reply.IsOk() && word == NoticeOffer.UseThisVersion && shown != null && shown == view.SelectedPairId) view.Done = (shown,string.Format(ClientText.Get(ClientKey.ThisVersionUsed, service),Text.DesktopText.Device,Text.DesktopText.Bin));
        // The host's change signal reads the list again when the pair's number of notices changed. Retry and the end of Always ignore can leave it.
        if (reply.IsOk() && (word == NoticeOffer.Retry || target.Item.Code == global::SyncShark.Core.Contracts.Text.MutedItemCode)) view.Refresh();
    }, parameter => parameter is NoticeChoices ? set && SetAllows(word) : RowAllows(parameter,word));

    // Every action keeps its click: the error found on the page, so that its answer can tell that one from a newer error, and the host for all its steps.
    private AsyncRelayCommand Bind(Func<object?,(string? Error,IStructuredHost Host),Task> run,Func<object?,bool> allowed) => view.Bind(async parameter =>
    {
        var clicked = (view.ErrorMessage,host.BindCommand()); var owner = Target(parameter);
        try { await run(parameter,clicked); }
        catch (Exception e) { var text = view.Report(e); Tell(clicked,owner == null ? text : HostOutcomeText.ForPair(owner.PairName,text)); }
    }, allowed);

    // The page's one error line: an answer replaces only the error that its own click found there. A newer error stays, and a failure is added to it.
    private void Tell((string? Error,IStructuredHost Host) clicked,string? failure)
    {
        ViewModelBase page = view; // Also the error that waits for the return to this device.
        if (page.ErrorMessage == null || page.ErrorMessage == clicked.Error) page.ErrorMessage = failure;
        else if (failure != null) page.ErrorMessage = ClientText.Format(ClientKey.HomeDetailPair,page.ErrorMessage,failure);
    }

    // The error line outlives the selection, so it names the pair even when Sync Shark itself did not answer.
    private static string? Failure(string pairName,ApiResult reply) => reply.IsOk() ? null : HostOutcomeText.ForPair(pairName,HostOutcomeText.Display(reply));

    // Bind before the preview or dialog. Only the host's terminal advances a page or contributes to the result.
    private async Task ApplySet((string? Error,IStructuredHost Host) clicked,string id,string method,string label,ClientKey done,Func<Task<object[]>> prepare)
    {
        var operation = done.ToString(); LogFiles.Start(operation,id); string? firstWord = null; string? stopped = LogFiles.Stopped;
        var send = clicked.Host.BindNoticeAction();
        var totals = new Dictionary<string,long>();
        bool sent = false;
        view.Done = null;
        try {
            var inputs = await prepare();
            if (inputs.Length == 0) return;
            Applying = true; Tell(clicked,null); view.Done = (id,ClientText.Format(ClientKey.NoticeApplying,label)); view.RaiseActions();
            var left = new Queue<object>(inputs);
            while (left.TryDequeue(out var first)) {
                var input = first;
                for (;;) {
                    ApiResult? reply = null;
                    var (result,stop) = await NoticePreview.Batch(method,input,
                        async () => reply = await Task.Run(() => send(method,input,CancellationToken.None)),HostOutcomeText.Display);
                    sent = true;
                    if (result == null && reply != null && method == HostMethods.PairSetExclusion && HostOutcomeText.TryAgain(reply, dialogs)) {
                        // The new previews hold what is still to be done, of every pair.
                        if (await prepare() is { Length: > 0 } fresh) { left = new(fresh); break; }
                    }
                    if (result == null) { stopped = reply == null || reply.IsOk() ? LogFiles.Unconfirmed : reply.Status; ShowResult(id, totals, done, stop); if (view.Away || view.Done == null) Tell(clicked,HostOutcomeText.ForPair(label,stop!)); return; }
                    firstWord ??= result.FirstNotDone;
                    foreach (var (word,count) in result.Counts) totals[word] = totals.GetValueOrDefault(word) + count;
                    ShowResult(id, totals, done, null);
                    if (result.Next == null) break;
                    input = ((ItemList)input) with { After = result.Next };
                }
            }
            stopped = null;
        } catch (InvalidDataException) { // Oversized requests are rejected before dispatch.
            stopped = ApiResult.Faults.Invalid; Tell(clicked,ClientText.Get(ClientKey.NoticeSelectFewer));
        } finally {
            var changed = totals.GetValueOrDefault(NoticeActionResult.Done);
            LogFiles.Summary(operation, changed, totals.Values.Sum()-changed, firstWord ?? stopped);
            Applying = false; view.RaiseActions();
            if (!sent) view.Done = null;
            else { view.StopPreview(); view.ApplyPairs(view.IsShown?.Invoke() != false); }
        }
    }

    private void ShowResult(string id, Dictionary<string,long> totals, ClientKey done, string? stop)
    {
        if (view.Done == null) return;
        var lines = new List<string>();
        var finished = totals.GetValueOrDefault(NoticeActionResult.Done);
        if (stop == null || totals.Count != 0) lines.Add(done == ClientKey.NoticeIgnored && finished == 1 ? ClientText.Get(ClientKey.OneNoticeIgnored) : ClientText.Format(done,finished));
        foreach (var (word,count) in totals) {
            if (word == NoticeActionResult.Done || count == 0) continue;
            if (word == NoticeActionResult.Changed && done is not (ClientKey.RenameDoneCount or ClientKey.NoticeStateDone)) {
                lines.Add(ClientText.Format(ClientKey.NoticeChangedCount,count));
                continue;
            }
            var reason = done == ClientKey.RenameDoneCount ? RenameCheck.OutcomeText(word) : FolderChangeText.Refusal(word,Text.DesktopText.Device);
            var uncertain = word == NoticeActionResult.Word(global::SyncShark.Core.Contracts.RenameOutcome.Unconfirmed);
            lines.Add(ClientText.Format(uncertain || word == NoticeActionResult.Changed ? ClientKey.NoticePreviewLine : ClientKey.NoticeFailureCount,count,reason ?? word));
        }
        if (stop != null) lines.Add(stop);
        view.Done = (id, lines.Aggregate((left,right) => ClientText.Format(ClientKey.HomeDetailPair,left,right)));
    }

    // An accepted Confirm can still report refused rows.
    private static string? Result(string pairName,ApiResult reply,bool rename) => reply.IsOk() && ApiExchange.Optional<NoticeActionResult>(reply) is { FirstNotDone: not null } result
        ? HostOutcomeText.ForPair(pairName,NoticePreview.Result(result,rename,Text.DesktopText.Device)) : Failure(pairName,reply);
    private (ItemInfo? Set,NoticeTarget? Owner) Targets(object? parameter) => parameter is NoticeChoices { Scope: [var one] }
        ? (one.Item,one) : (null,Target(parameter));

    // Rename in Dropbox and Swap character: the filtered set, or one row. The small box opens at once and its first preview fills it; Confirm
    // sends the lines the last preview admitted. Swap replaces the chosen character, or with none chosen every character Windows refuses.
    internal AsyncRelayCommand RenameAction(string word, bool swap) => Bind(async (parameter,clicked) =>
    {
        var (set,found) = Targets(parameter);
        if (found is not {} owner) return;
        var form = new RenameForm(clicked.Host,set == null ? new(owner.PairId,[new RenameLine(owner.Item.Path!,owner.Item.Code!)],true,Part:swap ? view.Choices.Filter.Part : null)
            : view.Choices.Filter.SetRename(owner.PairId,set,swap,view.HostSearch),swap);
        async Task<object[]> Confirm() {
            form.Edited();
            if (!dialogs.ConfirmRename(form)) return [];
            await form.Previewing;
            return form.Ready ? [form.Confirm()] : [];
        }
        await ConfirmAction(clicked,owner,set != null,HostMethods.For<ItemRename>(),form.Title,ClientKey.RenameDoneCount,Confirm);
    }, parameter => parameter is NoticeChoices ? OneGroupAllows(word) : RowAllows(parameter,word));

    private async Task ConfirmAction((string? Error,IStructuredHost Host) clicked,NoticeTarget owner,bool set,string method,string title,ClientKey done,Func<Task<object[]>> confirm)
    {
        if (set) { await ApplySet(clicked,view.SelectedPairId ?? owner.PairId,method,title,done,confirm); return; }
        view.Done = null;
        try {
            ApiResult reply;
            do {
                if (await confirm() is not [var input]) return;
                reply = await Task.Run(() => clicked.Host.Call(method,input));
            } while (method == HostMethods.PairSetExclusion && HostOutcomeText.TryAgain(reply, dialogs));
            var refused = Result(owner.PairName,reply,done == ClientKey.RenameDoneCount);
            Tell(clicked,refused);
            if (refused != null) view.Refresh();
        } catch (InvalidDataException e) { LogFiles.Report(method,e); Tell(clicked,ClientText.Get(ClientKey.NoticeSelectFewer)); }
    }

    // Keep a changed folder's pair, or Reset it with first-sync choices of its own. The host's change signal, not the answer, reads the list again.
    internal AsyncRelayCommand Roots(bool reset) => Bind(async (parameter,clicked) =>
    {
        if (Target(parameter) is not {} t || Pair(t.PairId) is not {} pair) return;
        var choices = reset ? new SyncChoices { Service = ClientText.Service(pair) } : null;
        var reply = await ConfirmRequest.AskRoots(dialogs, clicked.Host, PairFolders.Named(pair, view.AccountNames), choices, download => clicked.Host.Call(HostMethods.PairAcceptRoots,
            AcceptRoots.For(pair,choices?.DiffersValue,choices?.OneSide.Value) with { Download = download }), fromNotice: true);
        if (reply.Status != ApiResult.Cancelled) Tell(clicked,Failure(t.PairName,reply));
    }, parameter => !Applying && view.Offers == null && Target(parameter) is {} t && NoticeFilter.OffersRootChoices(t.Item,t.Hidden));

    // The row's Save dialog carries the listed reason through both preview and confirmation.
    internal AsyncRelayCommand Folder(string word, FolderChangeRow.Option from, FolderChangeRow.Option to) => Bind(async (parameter,clicked) =>
    {
        view.Done = null;
        if (Target(parameter) is not {} t) return;
        var pair = Pair(t.PairId);
        var choices = new SyncChoices { Rejoin = true, Service = pair == null ? ClientKey.Dropbox : ClientText.Service(pair) };
        if (await FolderSave.Confirm(clicked.Host, dialogs, t.PairId, [new(t.Item.Path!, from, to, choices)], t.Item.Code, mapping: pair) is not {} reply) return;
        var refused = Result(t.PairName, reply, rename: false);
        Tell(clicked, refused);
        if (reply.IsOk() && refused != null) view.Refresh();
    }, parameter => RowAllows(parameter, word));

    // A Save on notices: the filtered set, or one row without its own command. Each reason of each pair is previewed, one question is asked for all
    // of them, and each pair gets one Confirm of its previewed rows, so that a folder and an item inside it are saved together.
    internal AsyncRelayCommand StateAction(NoticeAction action, ClientKey confirmKey, AsyncRelayCommand? row) => Bind(async (parameter,clicked) =>
    {
        if (parameter is not NoticeChoices && row != null) { await row.ExecuteAsync(parameter); return; }
        var set = parameter is NoticeChoices; var state = action.State!;
        var targets = set ? view.Choices.Scope : Target(parameter) is {} one ? new[] { one } : [];
        if (targets.Length == 0) return;
        // The requests are those of the click: the filter and a pair's folders can change while the previews are read and the question is open.
        var filter = view.Choices.Filter; var roots = host.Pairs.ToDictionary(p => p.Definition.Id,p => p.Definition.Roots);
        var asked = targets.Select(t => (Owner:t,Notice:set ? filter.Notice(t.Item) : t.Item.Code!,Request:(set ? filter.SetPreview(t.PairId,t.Item,state,view.HostSearch)
            : new SetExclusion(t.PairId,[new FolderStateChange(t.Item.Path!,state,Notice:t.Item.Code)],true)) with { ExpectedRoots = roots.GetValueOrDefault(t.PairId) })).ToArray();
        var title = ClientText.Get(action.Label);
        string Lines(IEnumerable<FolderStateOutcome> rows) => NoticePreview.Lines(rows,action.Effect!.Value.ToString(),Text.DesktopText.Device) is { Length: > 0 } lines ? lines : ClientText.Get(ClientKey.NoticeChanged);
        async Task<object[]> Confirm() {
            var previews = new List<(NoticeTarget Owner,string Notice,IReadOnlyList<FolderStateOutcome> Rows)>();
            foreach (var (owner,notice,request) in asked) {
                var reply = await Task.Run(() => clicked.Host.Call(HostMethods.PairSetExclusion,request));
                var preview = reply.IsOk() ? ApiExchange.Optional<Page<FolderStateOutcome>>(reply) : null;
                if (NoticePreview.TooLarge(reply,preview)) { Tell(clicked,ClientText.Get(ClientKey.NoticeSelectFewer)); return []; }
                if (!reply.IsOk()) { Tell(clicked,Failure(owner.PairName,reply)); return []; }
                if (preview == null) { Tell(clicked,HostOutcomeText.ForPair(owner.PairName,ClientText.Get(ClientKey.NoticeUnreadable))); return []; }
                previews.Add((owner,notice,preview.Items));
            }
            var batches = previews.Select(p => (p.Owner,p.Notice,Rows:NoticePreview.Admitted(p.Rows,Text.DesktopText.Device))).Where(p => p.Rows.Length != 0)
                .Select(p => FolderChangeBatch.Batch(p.Owner.PairId,p.Rows.Select(o => (o.Path,state,(string?)null,(string?)null)),p.Notice,FolderChangeBatch.Outcomes(p.Rows))).ToArray();
            if (batches.Length == 0) {
                Tell(clicked,string.Join(Environment.NewLine,previews.Where(p => p.Rows.Count != 0).GroupBy(p => p.Owner.PairId)
                    .Select(pair => HostOutcomeText.ForPair(pair.First().Owner.PairName,Lines(pair.SelectMany(p => p.Rows)))).DefaultIfEmpty(ClientText.Get(ClientKey.NoticeChanged))));
                return [];
            }
            if (!dialogs.Confirm(new(title,Lines(previews.SelectMany(p => p.Rows)),ClientText.Format(confirmKey,batches.Sum(b => b.Rows.Count)),ClientText.Get(ClientKey.Cancel),false))) return [];
            return [.. batches.GroupBy(b => b.Id).Select(pair => pair.First() with { Rows = [.. pair.SelectMany(b => b.Rows)],
                ExpectedRoots = roots.GetValueOrDefault(pair.Key) })];
        }
        await ConfirmAction(clicked,targets[0],set,HostMethods.PairSetExclusion,title,ClientKey.NoticeStateDone,Confirm);
    }, parameter => parameter is NoticeChoices ? SetAllows(action.Word) : row?.CanExecute(parameter) ?? RowAllows(parameter,action.Word));
}
