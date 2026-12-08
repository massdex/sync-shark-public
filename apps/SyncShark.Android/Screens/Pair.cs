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

public sealed partial class Main
{
    private EditText Field(string label)
    {
        Label(label);
        var field = new EditText(this);
        field.SetSingleLine(true);
        page.AddView(field);
        return field;
    }

    private Spinner Choices(string label, params string[] names)
    {
        Label(label);
        var chooser = new Spinner(this);
        var adapter = new ArrayAdapter<string>(this, global::Android.Resource.Layout.SimpleSpinnerItem, names);
        adapter.SetDropDownViewResource(global::Android.Resource.Layout.SimpleSpinnerDropDownItem);
        chooser.Adapter = adapter;
        page.AddView(chooser);
        return chooser;
    }

    private Func<(string Differs, string OneSide)> FirstSyncChoices()
    {
        var differs = Choices("When files differ", "Newest wins", "Phone wins", "Dropbox wins");
        var single = Choices("Files on one side", "Respect deletes", "Keep everything", "Match exactly");
        return () => {
            var winner = new[] { OptionKeys.NewestValue, OptionKeys.PcValue, OptionKeys.DropboxValue }[differs.SelectedItemPosition];
            var oneSide = new[] { FolderStateChange.Respect, FolderStateChange.Keep, FolderStateChange.Match }[single.SelectedItemPosition];
            if (winner == OptionKeys.NewestValue && oneSide == FolderStateChange.Match)
                throw new InvalidOperationException("Choose Phone wins or Dropbox wins for Match exactly.");
            return (winner, oneSide);
        };
    }

    private void ShowPair(PairInfo pair)
    {
        if (pair != null) {
            EditPair(pair, new Dictionary<string, FolderStateChange>(PathNames.Comparer));
            return;
        }
        StartPage("Add pair");
        var form = page;
        var name = Field("Pair name");
        var local = Label("No phone folder selected");
        string selected = null;
        Button("Choose phone folder", () => FolderAccess.Pick(this, folder => local.Text = selected = folder));
        var remote = Field("Dropbox folder (starting with /)");
        var choices = FirstSyncChoices();
        Run(async () => {
            var accounts = Value<AccountInfo[]>(await Call("account.list", new AccountList()));
            if (page != form) return;
            if (accounts.Length == 0) { Label("Connect a Dropbox account in Settings first."); return; }
            var account = Choices("Dropbox account", accounts.Select(a => a.DisplayName ?? a.Id).ToArray());
            Button("Add pair", () => Run(() => {
                var (differs, oneSide) = choices();
                var add = new AddPair(name.Text, selected, remote.Text, accounts[account.SelectedItemPosition].Id, differs, oneSide);
                if (selected == null) throw new InvalidOperationException("Choose a phone folder first");
                var message = $"Sync {selected} with {remote.Text}?";
                if (oneSide == FolderStateChange.Match) message += " Files only on the losing side will be removed.";
                new AlertDialog.Builder(this).SetMessage(message).SetNegativeButton("Cancel", (_, _) => { })
                    .SetPositiveButton("Add", (_, _) => Run(async () => { await Call("pair.add", add); if (page == form) Home(); })).Show();
                return Task.CompletedTask;
            }));
        });
    }

    private static string StateName(string state) => state switch {
        FolderStateChange.PcOnly => "Only on this phone", FolderStateChange.DropboxOnly => "Only in Dropbox",
        FolderStateChange.NotSynced => "Not synced", FolderStateChange.Synced => "Synced", _ => state
    };

    private async Task<FolderStates> Preview(string id, params FolderStateChange[] changes) =>
        Value<FolderStates>(await Call("pair.setExclusion", new SetExclusion(id, changes, Preview: true)));

    private void EditPair(PairInfo pair, Dictionary<string, FolderStateChange> changes)
    {
        StartPage(pair.Definition.Name);
        var form = page;
        Label(pair.Definition.LocalRoot + " ↔ " + pair.Definition.RemoteRoot);
        async Task OpenFolder(string path)
        {
            var state = await Preview(pair.Definition.Id, new FolderStateChange(path));
            if (page == form) EditFolder(pair, state.Rows.Single(), changes);
        }
        async Task Browse(string side, string path)
        {
            var listing = Value<FolderChild[]>(await Call("folder.children", new FolderChildren(pair.Definition.Id, side, path, Paged: true)));
            if (page != form) return;
            var folders = listing.Where(child => child.IsFolder).ToArray();
            var dialog = new AlertDialog.Builder(this).SetTitle(path.Length == 0 ? pair.Definition.Name : path)
                .SetItems(folders.Select(child => child.Name).ToArray(), (_, e) => Run(() => Browse(side, PathNames.Child(path, folders[e.Which].Name))))
                .SetNegativeButton("Cancel", (_, _) => { });
            if (path.Length != 0) dialog.SetPositiveButton("Edit this folder", (_, _) => Run(() => OpenFolder(path)));
            dialog.Show();
        }
        Button("Browse phone folders", () => Run(() => Browse(OptionKeys.LocalValue, "")));
        Button("Browse Dropbox folders", () => Run(() => Browse(SetExclusion.Remote, "")));
        foreach (var rule in pair.Definition.Rules.Exclusions) Button(rule.Path, () => Run(() => OpenFolder(rule.Path)));
        foreach (var change in changes.Values) Button($"{change.Path}: {StateName(change.State)} (undo)", () => {
            changes.Remove(change.Path);
            EditPair(pair, changes);
        });
        if (changes.Count != 0) Button("Preview save", () => Run(async () => {
            var rows = changes.Values.ToArray();
            var preview = await Preview(pair.Definition.Id, rows);
            if (page != form) return;
            var message = string.Join("\n\n", preview.Rows.Zip(rows, Describe));
            new AlertDialog.Builder(this).SetTitle("Save folder settings?").SetMessage(message)
                .SetNegativeButton("Cancel", (_, _) => { })
                .SetPositiveButton("Save", (_, _) => Run(async () => {
                    await Call("pair.setExclusion", new SetExclusion(pair.Definition.Id, rows));
                    if (page == form) Home();
                })).Show();
        }));
    }

    private static string Describe(FolderStateOutcome row, FolderStateChange change)
    {
        var effect = row.Outcome switch {
            FolderStateOutcome.RemovePc => "Move the entire phone folder, including ignored files, to the app-private bin.",
            FolderStateOutcome.RemoveDropbox => "Remove the entire Dropbox folder, including ignored files. Recover it in Dropbox history.",
            FolderStateOutcome.CopyToPc => "Copy the kept Dropbox folder to this phone.",
            FolderStateOutcome.CopyToDropbox => "Copy the kept phone folder to Dropbox.",
            FolderStateOutcome.StopSync => "Keep both copies without syncing them.",
            FolderStateOutcome.SyncAgain => "Sync the folder again with the selected first-sync choices.",
            _ => "No change."
        };
        var counts = row.Files.HasValue && row.Bytes.HasValue ? $"{row.Files:N0} files, {row.Bytes:N0} bytes ({row.Counts})." : "Counts unknown.";
        if (change.OneSide == FolderStateChange.Match) effect += " Files only on the losing side will be removed.";
        if (row.Replaced.Count != 0) effect += " Replaces nested rules: " + string.Join(", ", row.Replaced);
        return $"{row.Path}: {StateName(row.Displayed)} → {StateName(row.State)}\n{effect}\n{counts}";
    }

    private void EditFolder(PairInfo pair, FolderStateOutcome row, Dictionary<string, FolderStateChange> changes, string selected = null)
    {
        StartPage(row.Path);
        Label("Current: " + StateName(row.Displayed));
        var chooser = Choices("Folder state", row.Reachable.Select(StateName).ToArray());
        chooser.SetSelection(row.Reachable.ToList().IndexOf(selected ?? row.Displayed));
        var choices = row.Displayed == FolderStateChange.NotSynced ? FirstSyncChoices() : null;
        Button("Apply to draft", () => Run(() => {
            var target = row.Reachable[chooser.SelectedItemPosition];
            var options = target == FolderStateChange.Synced ? choices?.Invoke() : null;
            changes[row.Path] = new FolderStateChange(row.Path, target, options?.Differs, options?.OneSide);
            EditPair(pair, changes);
            return Task.CompletedTask;
        }));
        Button("Cancel", () => EditPair(pair, changes));
    }
}
