using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Android.OS;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Renders the pair snapshot and restores the user's place when returning to Pairs.</summary>
internal sealed class PairsPage(Main ui)
{
    // Open sets these views before Main asks the page for anything.
    private ListView list = null!;
    private PairRows rows = null!;
    private View loading = null!, empty = null!;
    private FrameLayout note = null!; // What is to be said about another device.
    private TextView word = null!;
    private Button retry = null!, repairAll = null!;
    private Bundle? restore;
    private string[] asked = []; // The accounts of the pairs when their names were last looked at.
    internal IReadOnlyDictionary<string, string>? accounts;

    internal void Open(Bundle? state)
    {
        restore = state;
        ui.StartPage(ClientText.Get(ClientKey.Pairs), false);
        loading = InlineFolderLoad.Loading(ui, word = new TextView(ui));
        retry = ui.Button(ClientText.Get(ClientKey.Refresh), () => { LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(ClientKey.Refresh)); Show(retry, false); Show(loading, true); SyncService.Status.Refresh(); });
        retry.Id = Resource.Id.retry_pairs;
        repairAll = ui.Button(ClientText.Get(ClientKey.SyncAllNow), () => ui.Run(RepairAll));
        ui.Page.AddView(loading);
        ui.Page.AddView(note = new FrameLayout(ui));
        var gutter = ui.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gutter);
        foreach (var view in new[] { retry, repairAll, loading, note }) ((LinearLayout.LayoutParams)view.LayoutParameters!).SetMargins(gutter, gutter, gutter, gutter);
        empty = EmptyState.Show(ui.Page, ClientText.Get(ClientKey.EmptyPairs), action: ClientText.Get(ClientKey.AddPair), act: () => PairActivity.Open(ui));
        list = new ListView(ui) { ItemsCanFocus = true, Divider = null };
        list.SetClipToPadding(false);
        rows = new PairRows(ui); list.Adapter = rows; ui.Page.AddView(list);
        Update();
    }
    private static void Show(View view, bool shown) => view.Visibility = shown ? ViewStates.Visible : ViewStates.Gone;
    internal void Update()
    {
        AskAccounts();
        bool here = ui.Away == null;
        var pairs = ui.Viewed;
        rows.Update((pairs ?? []).OrderBy(p => p.Definition.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(), here ? accounts : null);
        if (ui.Snapshot.Items == null) word.Text = SyncService.StorageReason ?? ClientText.Get(ClientKey.LoadingRows);
        Show(loading, ui.Snapshot.Items == null && !ui.Snapshot.Failed);
        Show(retry, ui.Snapshot.Failed);
        ui.Note(note);
        Show(note, note.ChildCount != 0);
        Show(empty, pairs?.Count == 0);
        Show(empty.FindViewById(Resource.Id.empty_action)!, here);
        Show(list, rows.Count > 0); Show(repairAll, here && rows.Count > 0);
        if (restore != null && pairs != null) {
            RestorePosition(restore);
            restore = null;
        }
        ui.Follow(DateTime.Today);
    }
    /// <summary>Asks once for a Repair of each pair that is not paused and tells only what did not succeed, as the Pairs page of Windows does.</summary>
    private async Task RepairAll()
    {
        repairAll.Enabled = false;
        try {
            LogFiles.Start(nameof(ClientKey.SyncAllNow));
            var replies = await Task.WhenAll(ui.Pairs.Where(p => !p.Definition.Rules.Paused).Select(async p => (p.Definition.Name, Reply: await ui.Host.Repair(p.Definition.Id, false))));
            var failed = replies.Where(r => !r.Reply.IsOk()).ToArray();
            LogFiles.Summary(nameof(ClientKey.SyncAllNow), replies.Length - failed.Length, failed.Length);
            if (ui.IsFinishing || ui.IsDestroyed) return;
            ui.Tell(string.Join(System.Environment.NewLine, failed.Select(r => string.Format(ui.GetString(Resource.String.pair_action), r.Name,
                r.Reply.Status == ApiResult.Cancelled ? ClientText.Get(ClientKey.RunOutcomeStopped) : ScreenHost.Failure(r.Reply)))), failed.Length != 0);
        } finally { repairAll.Enabled = true; }
    }
    /// <summary>Reads the names of the accounts once while the page is open and its pairs have two or more, and again only when these accounts change. Until a name is here, and when it cannot be read, the path stands alone.</summary>
    private void AskAccounts()
    {
        if (!ui.IsPairs || ui.Snapshot.Items is not {} pairs) return;
        var ids = pairs.Select(p => p.Definition.ConnectionId).Distinct().Order(StringComparer.Ordinal).ToArray();
        if (asked.SequenceEqual(ids)) return;
        asked = ids;
        if (ids.Length < 2) { accounts = null; return; }
        ui.Run(async () => {
            try {
                var read = await Pair.Accounts(ui);
                if (asked != ids) return;
                accounts = read;
                Update();
            } catch (Exception error) when (InlineFolderLoad.Expected(error)) { LogFiles.Report(nameof(AccountList), error); }
        });
    }
    internal Bundle Store()
    {
        if (restore != null) return restore;
        var state = new Bundle();
        state.PutInt(nameof(list.FirstVisiblePosition), list.FirstVisiblePosition);
        state.PutInt(nameof(View.Top), list.GetChildAt(0)?.Top ?? 0);
        if (ui.CurrentFocus is {} focus) {
            var position = list.GetPositionForView(focus);
            if (position >= 0 && position < rows.Count) {
                state.PutString(nameof(PairId.Id), rows[position].Definition.Id);
                state.PutInt(nameof(ui.CurrentFocus), focus.Id);
            }
        }
        return state;
    }
    private void RestorePosition(Bundle saved)
    {
        list.SetSelectionFromTop(saved.GetInt(nameof(list.FirstVisiblePosition)), saved.GetInt(nameof(View.Top)));
        if (saved.GetString(nameof(PairId.Id)) is not {} id) return;
        list.Post(() => {
            for (var i = 0; i < list.ChildCount; i++) {
                var position = list.FirstVisiblePosition + i;
                if (position < rows.Count && rows[position].Definition.Id == id)
                    list.GetChildAt(i)?.FindViewById(saved.GetInt(nameof(ui.CurrentFocus)))?.RequestFocus();
            }
        });
    }
}
