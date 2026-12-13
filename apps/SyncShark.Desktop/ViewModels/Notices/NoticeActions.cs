using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

internal sealed class NoticeActions(NoticesViewModel view, IStructuredHost host, IDialogService dialogs)
{
    internal bool Applying { get; private set; }
    private NoticeTarget? Target(object? parameter) => parameter is null ? view.Detail?.Target : parameter as NoticeTarget;
    private bool RowAllows(object? parameter,string word) => Target(parameter) is {} t && NoticeOffer.Row(t.Item,t.Hidden,word);
    // Summaries still loading or failed for the current filter are not the filtered set.
    private bool Settled => !Applying && !view.Reading && view.ReadError == null;
    private bool SetAllows(string word) => Settled && NoticeOffer.Set(view.Choices.Filter.Scope,word);
    private bool OneGroupAllows(string word) => Settled && NoticeOffer.OneSet(view.Choices.Filter.Scope,word);
    private static NoticeTarget SetTarget(PairInfo owner,ItemInfo item,bool hidden) => new(owner.Definition.Id,owner.Definition.Name,item,hidden);

    internal AsyncRelayCommand Action(string word, Func<NoticeTarget,Task<ApiResult>?> send, bool set = true) => view.BindAction(async parameter =>
    {
        if (parameter is NoticeChoices chosen)
        {
            // The whole filtered set, each summary's rows read one page at a time; one host call per row.
            if (view.Pair is not {} owner) return;
            var hidden = view.Ignored; var scope = chosen.Filter.Scope; var total = NoticeOffer.Count(scope);
            var walks = scope.Select(summary => chosen.Filter.SetPage(owner.Definition.Id,hidden,summary,view.HostSearch)).ToArray();
            IProgress<int> shown = new Progress<int>(done => { if (Applying) view.Done = ClientText.Format(ClientKey.NoticeGroupProgress,done,total); });
            Applying = true; view.RaiseActions();
            try {
                view.ActionError = await Task.Run(async () => {
                    int tried = 0, failures = 0; string? firstFailure = null;
                    void Count(string? error) { tried++; if (error != null) { failures++; firstFailure ??= error; } shown.Report(tried); }
                    foreach (var walk in walks)
                        if (await NoticeQuery.Walk(host,walk,async item => Count(HostOutcomeText.Failure(owner.Definition.Name,await send(SetTarget(owner,item,hidden))!))) is {} error)
                            Count(HostOutcomeText.ForPair(owner.Definition.Name,error));
                    return failures == 0 ? null : ClientText.Format(ClientKey.NoticeGroupFailed,failures,tried,firstFailure);
                });
            } finally { Applying = false; view.Done = null; view.Refresh(); }
            return;
        }
        if (Target(parameter) is not {} target || send(target) is not {} pending) return;
        var reply = await pending;
        if (reply.IsOk()) view.Refresh();
        view.ActionError = HostOutcomeText.Failure(target.PairName,reply);
    }, parameter => parameter is NoticeChoices ? set && SetAllows(word) : RowAllows(parameter,word));

    // An accepted Confirm can still report refused rows.
    private static string? Result(string pairName,ApiResult reply,bool rename) => reply.IsOk() && HostOutcomeText.Data<NoticeActionResult>(reply) is { FirstNotDone: not null } result
        ? NoticePreview.Result(result,rename,Text.DesktopText.Device) : HostOutcomeText.Failure(pairName,reply);
    // The filtered set's one summary as a target of the shown pair, or one row.
    private (ItemInfo? Set,NoticeTarget? Owner) Targets(object? parameter) => parameter is NoticeChoices { Filter.Scope: [var one] } && view.Pair is {} owner
        ? (one,SetTarget(owner,one,view.Ignored)) : (null,Target(parameter));

    // Rename in Dropbox and Swap character: the filtered set, or one row. The small box opens at once and its first preview fills it; Confirm
    // sends the lines the last preview admitted. Swap replaces the chosen character, or with none chosen every character Windows refuses.
    internal AsyncRelayCommand RenameAction(string word, bool swap) => view.BindAction(async parameter =>
    {
        var (set,found) = Targets(parameter);
        if (found is not {} owner) return;
        var form = new RenameForm(host,set == null ? new(owner.PairId,[new RenameLine(owner.Item.Path!,owner.Item.Code!)],true,Part:swap ? view.Choices.Filter.Part : null)
            : view.Choices.Filter.SetRename(owner.PairId,set,swap,view.HostSearch),swap);
        form.Edited();
        if (!dialogs.ConfirmRename(form)) return;
        await form.Previewing;
        if (!form.Ready) return;
        ApiResult reply;
        try { reply = await Task.Run(() => host.Call(HostMethods.For<ItemRename>(),form.Confirm())); }
        catch (InvalidDataException) { view.ActionError = ClientText.Get(ClientKey.NoticeSelectFewer); return; }
        view.ActionError = Result(owner.PairName,reply,rename:true);
        view.Refresh();
    }, parameter => parameter is NoticeChoices ? OneGroupAllows(word) : RowAllows(parameter,word));

    // The row's Save dialog carries the listed reason through both preview and confirmation.
    internal AsyncRelayCommand Folder(string word, FolderChangeRow.Option from, FolderChangeRow.Option to) => view.BindAction(async parameter =>
    {
        if (Target(parameter) is not {} t || await FolderSave.Confirm(host, dialogs, t.PairId, [new(t.Item.Path!, from, to)], t.Item.Code) is not {} reply) return;
        view.ActionError = Result(t.PairName, reply, rename: false);
        if (reply.IsOk()) view.Refresh();
    }, parameter => RowAllows(parameter, word));

    // A Save on notices: the filtered set, or one row without its own command; one Preview, then one Confirm of the previewed rows.
    internal AsyncRelayCommand StateAction(string word, string state, ClientKey titleKey, ClientKey confirmKey, ClientKey resultKey, AsyncRelayCommand? row) => view.BindAction(async parameter =>
    {
        if (parameter is not NoticeChoices && row != null) { await row.ExecuteAsync(parameter); return; }
        var (set,found) = Targets(parameter);
        if (found is not {} owner) return;
        var notice = set != null ? view.Choices.Filter.Notice(set) : owner.Item.Code!; var fewer = ClientText.Get(ClientKey.NoticeSelectFewer);
        async Task<ApiResult?> Send(SetExclusion input) { try { return await Task.Run(() => host.Call(HostMethods.PairSetExclusion,input)); } catch (InvalidDataException) { return null; } } // A request over the frame is refused before sending.
        var reply = await Send(set == null ? new(owner.PairId,[new FolderStateChange(owner.Item.Path!,state,Notice:notice)],true)
            : view.Choices.Filter.SetPreview(owner.PairId,set,state,view.HostSearch));
        if (reply == null || NoticePreview.TooLarge(reply,reply.IsOk() ? HostOutcomeText.Data<Page<FolderStateOutcome>>(reply) : null)) { view.ActionError = fewer; return; }
        if (!reply.IsOk()) { view.ActionError = HostOutcomeText.ForPair(owner.PairName,reply); return; }
        if (HostOutcomeText.Data<Page<FolderStateOutcome>>(reply) is not {} preview) { view.ActionError = ClientText.Get(ClientKey.NoticeUnreadable); return; }
        var lines = NoticePreview.Lines(preview.Items,resultKey.ToString(),Text.DesktopText.Device);
        var admitted = NoticePreview.Admitted(preview.Items,Text.DesktopText.Device);
        if (admitted.Length == 0) { view.ActionError = lines; return; }
        if (!dialogs.Confirm(new(ClientText.Get(titleKey),lines,ClientText.Format(confirmKey,admitted.Length),ClientText.Get(ClientKey.CancelSafe),false))) return;
        reply = await Send(FolderChangeBatch.Batch(owner.PairId,admitted.Select(o => (o.Path,state,(string?)null,(string?)null)),notice,FolderChangeBatch.Outcomes(admitted)));
        if (reply == null) { view.ActionError = fewer; return; }
        view.ActionError = Result(owner.PairName,reply,rename:false);
        view.Refresh();
    }, parameter => parameter is NoticeChoices ? OneGroupAllows(word) : row?.CanExecute(parameter) ?? RowAllows(parameter,word));
}
