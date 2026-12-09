using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using global::Android.App;
using global::Android.Widget;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Android.Screens;

internal sealed class Pair(ScreenActivity ui)
{
    private EditText Field(string label)
    {
        ui.Label(label);
        var field = new EditText(ui);
        field.SetSingleLine(true);
        ui.Page.AddView(field);
        return field;
    }

    private Spinner Choices(LinearLayout form, string label, params string[] names)
    {
        ui.Label(label, form);
        var chooser = new Spinner(ui);
        var adapter = new ArrayAdapter<string>(ui, global::Android.Resource.Layout.SimpleSpinnerItem, names);
        adapter.SetDropDownViewResource(global::Android.Resource.Layout.SimpleSpinnerDropDownItem);
        chooser.Adapter = adapter;
        form.AddView(chooser);
        return chooser;
    }

    private Func<(string Differs, string OneSide)> FirstSyncChoices(LinearLayout form)
    {
        var differs = Choices(form, ui.GetString(Resource.String.when_files_differ), ui.GetString(Resource.String.newest_wins), ui.GetString(Resource.String.phone_wins), ui.GetString(Resource.String.dropbox_wins));
        var single = Choices(form, ui.GetString(Resource.String.files_on_one_side), ui.GetString(Resource.String.respect_deletes), ui.GetString(Resource.String.keep_everything), ui.GetString(Resource.String.match_exactly));
        return () => {
            var winner = new[] { OptionKeys.NewestValue, OptionKeys.PcValue, OptionKeys.DropboxValue }[differs.SelectedItemPosition];
            var oneSide = new[] { FolderStateChange.Respect, FolderStateChange.Keep, FolderStateChange.Match }[single.SelectedItemPosition];
            if (winner == OptionKeys.NewestValue && oneSide == FolderStateChange.Match)
                throw new System.ComponentModel.WarningException(ui.GetString(Resource.String.match_requires_winner));
            return (winner, oneSide);
        };
    }

    internal void ShowPair(PairInfo pair)
    {
        if (pair != null) {
            EditPair(pair, new Dictionary<string, FolderStateChange>(PathNames.Comparer));
            return;
        }
        ui.StartPage(ui.GetString(Resource.String.add_pair));
        var form = ui.Page;
        var name = Field(ui.GetString(Resource.String.pair_name));
        var local = ui.Label(ui.GetString(Resource.String.no_phone_folder_selected));
        string selected = null;
        ui.Button(ui.GetString(Resource.String.choose_phone_folder), () => FolderAccess.Pick(ui, folder => local.Text = selected = folder));
        var remote = Field(ui.GetString(Resource.String.dropbox_folder_starting_with));
        var choices = FirstSyncChoices(form);
        ui.Run(async () => {
            var accounts = ScreenHost.Value<AccountInfo[]>(await ui.Host.Call("account.list", new AccountList()));
            if (ui.Page != form) return;
            if (accounts.Length == 0) { ui.Label(ui.GetString(Resource.String.connect_a_dropbox_account_in_settings_first)); return; }
            var account = Choices(form, ui.GetString(Resource.String.dropbox_account), accounts.Select(a => a.DisplayName ?? a.Id).ToArray());
            ui.Button(ui.GetString(Resource.String.add_pair), () => ui.Run(() => {
                var pairName = name.Text;
                var dropboxFolder = remote.Text;
                var accountId = accounts.ElementAtOrDefault(account.SelectedItemPosition)?.Id;
                if (string.IsNullOrWhiteSpace(pairName) || string.IsNullOrWhiteSpace(selected) || dropboxFolder?.StartsWith('/') != true || string.IsNullOrWhiteSpace(accountId))
                    throw new System.ComponentModel.WarningException(ui.GetString(Resource.String.invalid_pair_fields));
                var (differs, oneSide) = choices();
                var add = new AddPair(pairName, selected, dropboxFolder, accountId, differs, oneSide);
                var message = string.Format(ui.GetString(Resource.String.confirm_roots), selected, dropboxFolder);
                if (oneSide == FolderStateChange.Match) message += ui.GetString(Resource.String.match_removal_warning);
                new AlertDialog.Builder(ui).SetMessage(message).SetNegativeButton(Resource.String.cancel, (_, _) => { })
                    .SetPositiveButton(Resource.String.add, (_, _) => ui.Run(async () => { await ui.Host.Call("pair.add", add); if (ui.Page == form) ui.Finish(); })).Show();
                return Task.CompletedTask;
            }));
        });
    }

    private string StateName(string state) => state switch {
        FolderStateChange.PcOnly => ui.GetString(Resource.String.only_on_this_phone), FolderStateChange.DropboxOnly => ui.GetString(Resource.String.only_in_dropbox),
        FolderStateChange.NotSynced => ui.GetString(Resource.String.not_synced), FolderStateChange.Synced => ui.GetString(Resource.String.synced), _ => state
    };

    internal async Task<FolderStates> Preview(string id, params FolderStateChange[] changes) =>
        ScreenHost.Value<FolderStates>(await ui.Host.Call("pair.setExclusion", new SetExclusion(id, changes, Preview: true)));

    private void EditPair(PairInfo pair, Dictionary<string, FolderStateChange> changes)
    {
        ui.StartPage(pair.Definition.Name);
        var form = ui.Page;
        ui.Label(pair.Definition.LocalRoot + ui.GetString(Resource.String.root_separator) + pair.Definition.RemoteRoot);
        async Task OpenFolder(string path)
        {
            var state = await Preview(pair.Definition.Id, new FolderStateChange(path));
            if (ui.Page == form) EditFolder(pair, state.Rows.Single(), changes);
        }
        ui.Button(ui.GetString(Resource.String.browse_phone_folders), () => ui.Run(() => Browse(pair, form, OptionKeys.LocalValue, string.Empty, OpenFolder)));
        ui.Button(ui.GetString(Resource.String.browse_dropbox_folders), () => ui.Run(() => Browse(pair, form, SetExclusion.Remote, string.Empty, OpenFolder)));
        foreach (var rule in pair.Definition.Rules.Exclusions) ui.Button(rule.Path, () => ui.Run(() => OpenFolder(rule.Path)));
        foreach (var change in changes.Values) ui.Button(string.Format(ui.GetString(Resource.String.draft_row), change.Path, StateName(change.State)), () => {
            changes.Remove(change.Path);
            EditPair(pair, changes);
        });
        if (changes.Count != 0) ui.Button(ui.GetString(Resource.String.preview_save), () => ui.Run(async () => {
            var rows = changes.Values.ToArray();
            var preview = await Preview(pair.Definition.Id, rows);
            if (ui.Page != form) return;
            var message = string.Join(ui.GetString(Resource.String.paragraph_break), preview.Rows.Zip(rows, Describe));
            new AlertDialog.Builder(ui).SetTitle(Resource.String.save_question).SetMessage(message)
                .SetNegativeButton(Resource.String.cancel, (_, _) => { })
                .SetPositiveButton(Resource.String.save, (_, _) => ui.Run(async () => {
                    await ui.Host.Call("pair.setExclusion", new SetExclusion(pair.Definition.Id, rows));
                    if (ui.Page == form) ui.Finish();
                })).Show();
        }));
    }

    private async Task Browse(PairInfo pair, LinearLayout form, string side, string path, Func<string, Task> openFolder)
    {
        var listing = ScreenHost.Value<FolderChild[]>(await ui.Host.Call("folder.children", new FolderChildren(pair.Definition.Id, side, path, Paged: true)));
        if (ui.Page != form) return;
        var folders = listing.Where(child => child.IsFolder).ToArray();
        var dialog = new AlertDialog.Builder(ui).SetTitle(path.Length == 0 ? pair.Definition.Name : path)
            .SetItems(folders.Select(child => child.Name).ToArray(), (_, e) => ui.Run(() => Browse(pair, form, side, PathNames.Child(path, folders[e.Which].Name), openFolder)))
            .SetNegativeButton(Resource.String.cancel, (_, _) => { });
        if (path.Length != 0) dialog.SetPositiveButton(Resource.String.edit_this_folder, (_, _) => ui.Run(() => openFolder(path)));
        dialog.Show();
    }

    private string Describe(FolderStateOutcome row, FolderStateChange change)
    {
        var effect = row.Outcome switch {
            FolderStateOutcome.RemovePc => ui.GetString(Resource.String.remove_phone_effect),
            FolderStateOutcome.RemoveDropbox => ui.GetString(Resource.String.remove_dropbox_effect),
            FolderStateOutcome.CopyToPc => ui.GetString(Resource.String.copy_to_phone_effect),
            FolderStateOutcome.CopyToDropbox => ui.GetString(Resource.String.copy_to_dropbox_effect),
            FolderStateOutcome.StopSync => ui.GetString(Resource.String.keep_both_copies_without_syncing_them),
            FolderStateOutcome.SyncAgain => ui.GetString(Resource.String.rejoin_effect),
            _ => ui.GetString(Resource.String.no_change)
        };
        var counts = row.Files.HasValue && row.Bytes.HasValue ? string.Format(ui.GetString(Resource.String.folder_counts), row.Files, row.Bytes, row.Counts) : ui.GetString(Resource.String.counts_unknown);
        if (change.OneSide == FolderStateChange.Match) effect += ui.GetString(Resource.String.match_removal_warning);
        if (row.Replaced.Count != 0) effect += ui.GetString(Resource.String.replaces_nested_rules) + string.Join(ui.GetString(Resource.String.list_separator), row.Replaced);
        return string.Format(ui.GetString(Resource.String.folder_preview), row.Path, StateName(row.Displayed), StateName(row.State), effect, counts);
    }

    internal void EditFolder(PairInfo pair, FolderStateOutcome row, Dictionary<string, FolderStateChange> changes, string selected = null)
    {
        var form = new LinearLayout(ui) { Orientation = Orientation.Vertical };
        var scroll = new ScrollView(ui);
        scroll.AddView(form);
        ui.Label(ui.GetString(Resource.String.current) + StateName(row.Displayed), form);
        var chooser = Choices(form, ui.GetString(Resource.String.folder_state), row.Reachable.Select(StateName).ToArray());
        chooser.SetSelection(row.Reachable.ToList().IndexOf(selected ?? row.Displayed));
        var choices = row.Displayed == FolderStateChange.NotSynced ? FirstSyncChoices(form) : null;
        new AlertDialog.Builder(ui).SetTitle(row.Path).SetView(scroll)
            .SetNegativeButton(Resource.String.cancel, (_, _) => { })
            .SetPositiveButton(Resource.String.apply_to_draft, (_, _) => ui.Run(() => {
                var target = row.Reachable[chooser.SelectedItemPosition];
                var options = target == FolderStateChange.Synced ? choices?.Invoke() : null;
                changes[row.Path] = new FolderStateChange(row.Path, target, options?.Differs, options?.OneSide);
                EditPair(pair, changes);
                return Task.CompletedTask;
            })).Show();
    }
}
