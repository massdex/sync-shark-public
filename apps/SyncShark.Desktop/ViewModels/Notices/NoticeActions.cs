using SyncShark.Cli.Shared;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

internal sealed class NoticeActions(NoticesViewModel view, IStructuredHost host, IDialogService dialogs)
{
    internal bool Applying { get; private set; }
    private NoticeTarget? Target(object? parameter) => parameter is null ? view.Detail?.Target : parameter as NoticeTarget;
    private bool RowAllows(object? parameter,string word) => !Applying && Target(parameter) is {} t && NoticeOffer.Row(t.Item,t.Hidden,word);
    // Summaries still loading or failed for the current filter are not the filtered set.
    private bool Settled => !Applying && !view.Reading && view.ReadError == null;
    private bool SetAllows(string word) => Settled && NoticeOffer.Set(view.Choices.Filter.Scope,word);
    private bool OneGroupAllows(string word) => Settled && NoticeOffer.OneSet(view.Choices.Filter.Scope,word);
    private static NoticeTarget SetTarget(PairInfo owner,ItemInfo item,bool hidden) => new(owner.Definition.Id,owner.Definition.Name,item,hidden);

    internal AsyncRelayCommand Action(string word, Func<NoticeTarget,Task<ApiResult>?> send, bool set = true) => view.Bind(async parameter =>
    {
        if (parameter is NoticeChoices chosen)
        {
            if (view.SelectedPairId is not {} id) return;
            var pages = chosen.Filter.Scope.Select(summary => chosen.Filter.SetPage(id,view.Ignored,summary,view.HostSearch)).ToArray();
            var (method,label,done) = word == NoticeOffer.Retry ? (HostMethods.ItemRetry,NoticeActionDisplay.Retry.Label,ClientKey.NoticeRetryQueued)
                : word == NoticeOffer.Ignore ? (HostMethods.ItemSetIgnored,NoticeActionDisplay.Ignore.Label,ClientKey.NoticeIgnored)
                : (HostMethods.ItemSetIgnored,NoticeActionDisplay.Restore.Label,ClientKey.NoticeRestored);
            await ApplySet(id,method,label,done,() => Task.FromResult<object[]>(pages));
            return;
        }
        view.Done = null;
        if (Target(parameter) is not {} target || send(target) is not {} pending) return;
        var reply = await pending;
        if (reply.IsOk()) view.Refresh();
        view.ErrorMessage = HostOutcomeText.Failure(target.PairName,reply);
    }, parameter => parameter is NoticeChoices ? set && SetAllows(word) : RowAllows(parameter,word));

    // Bind before the preview or dialog. Only the host's terminal advances a page or contributes to the result.
    private async Task ApplySet(string id,string method,string label,ClientKey done,Func<Task<object[]>> prepare)
    {
        var operation = done.ToString(); LogFiles.Start(operation,id); string? firstWord = null; string? stopped = LogFiles.Stopped;
        var send = host.BindNoticeAction();
        var totals = new Dictionary<string,long>();
        bool sent = false;
        view.Done = null;
        try {
            var inputs = await prepare();
            if (inputs.Length == 0) return;
            Applying = true; view.ErrorMessage = null; view.Done = (id,ClientText.Format(ClientKey.NoticeApplying,label)); view.RaiseActions();
            foreach (var first in inputs) {
                object input = first;
                for (;;) {
                    ApiResult? reply = null;
                    var (result,stop) = await NoticePreview.Batch(method,input,
                        async () => reply = await Task.Run(() => send(method,input,CancellationToken.None)),HostOutcomeText.Display);
                    sent = true;
                    if (result == null && reply != null && method == HostMethods.PairSetExclusion && HostOutcomeText.TryAgain(reply, dialogs)) {
                        if (await prepare() is [var fresh]) { input = fresh; continue; }
                    }
                    if (result == null) { stopped = reply == null || reply.IsOk() ? LogFiles.Unconfirmed : reply.Status; ShowResult(id, totals, done, stop); return; }
                    firstWord ??= result.FirstNotDone;
                    foreach (var (word,count) in result.Counts) totals[word] = totals.GetValueOrDefault(word) + count;
                    ShowResult(id, totals, done, null);
                    if (result.Next == null) break;
                    input = ((ItemList)input) with { After = result.Next };
                }
            }
            stopped = null;
        } catch (InvalidDataException) { // Oversized requests are rejected before dispatch.
            stopped = ApiResult.Faults.Invalid; view.ErrorMessage = ClientText.Get(ClientKey.NoticeSelectFewer);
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
        if (stop == null || totals.Count != 0) lines.Add(ClientText.Format(done,totals.GetValueOrDefault(NoticeActionResult.Done)));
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
    private static string? Result(string pairName,ApiResult reply,bool rename) => reply.IsOk() && HostOutcomeText.Data<NoticeActionResult>(reply) is { FirstNotDone: not null } result
        ? NoticePreview.Result(result,rename,Text.DesktopText.Device) : HostOutcomeText.Failure(pairName,reply);
    // The filtered set's one summary as a target of the shown pair, or one row.
    private (ItemInfo? Set,NoticeTarget? Owner) Targets(object? parameter) => parameter is NoticeChoices { Filter.Scope: [var one] } && view.Pair is {} owner
        ? (one,SetTarget(owner,one,view.Ignored)) : (null,Target(parameter));

    // Rename in Dropbox and Swap character: the filtered set, or one row. The small box opens at once and its first preview fills it; Confirm
    // sends the lines the last preview admitted. Swap replaces the chosen character, or with none chosen every character Windows refuses.
    internal AsyncRelayCommand RenameAction(string word, bool swap) => view.Bind(async parameter =>
    {
        var (set,found) = Targets(parameter);
        if (found is not {} owner) return;
        var form = new RenameForm(host,set == null ? new(owner.PairId,[new RenameLine(owner.Item.Path!,owner.Item.Code!)],true,Part:swap ? view.Choices.Filter.Part : null)
            : view.Choices.Filter.SetRename(owner.PairId,set,swap,view.HostSearch),swap);
        async Task<object[]> Confirm() {
            form.Edited();
            if (!dialogs.ConfirmRename(form)) return [];
            await form.Previewing;
            return form.Ready ? [form.Confirm()] : [];
        }
        await ConfirmAction(owner,set,HostMethods.For<ItemRename>(),form.Title,ClientKey.RenameDoneCount,Confirm);
    }, parameter => parameter is NoticeChoices ? OneGroupAllows(word) : RowAllows(parameter,word));

    private async Task ConfirmAction(NoticeTarget owner,ItemInfo? set,string method,string title,ClientKey done,Func<Task<object[]>> confirm)
    {
        if (set != null) { await ApplySet(owner.PairId,method,title,done,confirm); return; }
        view.Done = null;
        try {
            ApiResult reply;
            do {
                if (await confirm() is not [var input]) return;
                reply = await Task.Run(() => host.Call(method,input));
            } while (method == HostMethods.PairSetExclusion && HostOutcomeText.TryAgain(reply, dialogs));
            view.ErrorMessage = Result(owner.PairName,reply,done == ClientKey.RenameDoneCount);
            view.Refresh();
        } catch (InvalidDataException) { view.ErrorMessage = ClientText.Get(ClientKey.NoticeSelectFewer); }
    }

    // The row's Save dialog carries the listed reason through both preview and confirmation.
    internal AsyncRelayCommand Folder(string word, FolderChangeRow.Option from, FolderChangeRow.Option to) => view.Bind(async parameter =>
    {
        view.Done = null;
        if (Target(parameter) is not {} t || await FolderSave.Confirm(host, dialogs, t.PairId, [new(t.Item.Path!, from, to)], t.Item.Code) is not {} reply) return;
        view.ErrorMessage = Result(t.PairName, reply, rename: false);
        if (reply.IsOk()) view.Refresh();
    }, parameter => RowAllows(parameter, word));

    // A Save on notices: the filtered set, or one row without its own command; one Preview, then one Confirm of the previewed rows.
    internal AsyncRelayCommand StateAction(string word, string state, ClientKey titleKey, ClientKey confirmKey, ClientKey resultKey, AsyncRelayCommand? row) => view.Bind(async parameter =>
    {
        if (parameter is not NoticeChoices && row != null) { await row.ExecuteAsync(parameter); return; }
        var (set,found) = Targets(parameter);
        if (found is not {} owner) return;
        var notice = set != null ? view.Choices.Filter.Notice(set) : owner.Item.Code!; var fewer = ClientText.Get(ClientKey.NoticeSelectFewer);
        var title = ClientText.Get(titleKey);
        async Task<object[]> Confirm() {
            var request = set == null ? new SetExclusion(owner.PairId,[new FolderStateChange(owner.Item.Path!,state,Notice:notice)],true)
                : view.Choices.Filter.SetPreview(owner.PairId,set,state,view.HostSearch);
            var reply = await Task.Run(() => host.Call(HostMethods.PairSetExclusion,request));
            var preview = reply.IsOk() ? HostOutcomeText.Data<Page<FolderStateOutcome>>(reply) : null;
            if (NoticePreview.TooLarge(reply,preview)) { view.ErrorMessage = fewer; return []; }
            if (!reply.IsOk()) { view.ErrorMessage = HostOutcomeText.ForPair(owner.PairName,reply); return []; }
            if (preview == null) { view.ErrorMessage = ClientText.Get(ClientKey.NoticeUnreadable); return []; }
            var lines = NoticePreview.Lines(preview.Items,resultKey.ToString(),Text.DesktopText.Device);
            var admitted = NoticePreview.Admitted(preview.Items,Text.DesktopText.Device);
            if (admitted.Length == 0) { view.ErrorMessage = lines; return []; }
            if (!dialogs.Confirm(new(title,lines,ClientText.Format(confirmKey,admitted.Length),ClientText.Get(ClientKey.CancelSafe),false))) return [];
            return [FolderChangeBatch.Batch(owner.PairId,admitted.Select(o => (o.Path,state,(string?)null,(string?)null)),notice,FolderChangeBatch.Outcomes(admitted))];
        }
        await ConfirmAction(owner,set,HostMethods.PairSetExclusion,title,ClientKey.NoticeStateDone,Confirm);
    }, parameter => parameter is NoticeChoices ? OneGroupAllows(word) : row?.CanExecute(parameter) ?? RowAllows(parameter,word));
}
