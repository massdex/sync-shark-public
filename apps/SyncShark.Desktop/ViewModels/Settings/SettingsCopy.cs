using System.IO;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Saves a copy of the pairs and settings and restores one after a question; its failure stays on its own row.</summary>
public sealed class SettingsCopy : ViewModelBase
{
    private string? result;
    private bool busy;

    internal SettingsCopy(IStructuredHost? host, IDialogService? dialogs)
    {
        Save = Bind(_ => Alone(() => SaveAsync(host!, dialogs!)), _ => !busy && host != null && dialogs != null);
        Restore = Bind(_ => Alone(() => RestoreAsync(host!, dialogs!)), _ => !busy && host != null && dialogs != null);
    }

    /// <summary>Saves a copy in a chosen folder.</summary>
    public AsyncRelayCommand Save { get; }

    /// <summary>Lists a chosen copy, then restores it once confirmed.</summary>
    public AsyncRelayCommand Restore { get; }

    /// <summary>Where the copy was saved, or one line for each restored pair.</summary>
    public string? Result { get => result; private set => SetProperty(ref result, value); }

    // One at a time: neither starts while the other runs, its questions included.
    private async Task Alone(Func<Task> work)
    {
        void Mark(bool runs) { busy = runs; Save.RaiseCanExecuteChanged(); Restore.RaiseCanExecuteChanged(); }
        Mark(true);
        try { await work(); }
        finally { Mark(false); }
    }

    private async Task SaveAsync(IStructuredHost host, IDialogService dialogs)
    {
        Result = null;
        ClearError();
        if (dialogs.PickFolder(null) is not { } folder) return;
        var reply = await host.Call(HostMethods.For<BackupSave>(),
            new BackupSave(Path.Combine(folder, global::SyncShark.Core.Contracts.ResourceNames.SettingsFile)));
        if (!reply.IsOk()) throw new InvalidOperationException(HostOutcomeText.Display(reply));
        Result = ClientText.Format(ClientKey.BackupSaved, ApiExchange.Optional<string>(reply));
    }

    // Nothing changes before the list is confirmed, and then exactly the list is restored.
    private async Task RestoreAsync(IStructuredHost host, IDialogService dialogs)
    {
        Result = null;
        ClearError();
        if (dialogs.PickFile(null) is not { } path) return;
        Task<ApiResult> Send(BackupRestore request) => host.Call(HostMethods.For<BackupRestore>(), request);
        static T Value<T>(ApiResult reply) where T : class => ApiExchange.Optional<T>(reply) ?? throw new InvalidOperationException(HostOutcomeText.Display(reply));
        var listed = Value<RestoreList>(await Send(new(path, Preview: true)));
        var title = ClientText.Get(ClientKey.FilesRestore);
        if (!dialogs.Confirm(new(title, string.Join(Environment.NewLine, listed.Items.Select(row => row.Text)), title,
            ClientText.Get(ClientKey.Cancel), false))) return;
        var rows = Value<Page<RestoreRow>>(await Send(new(Listed: listed))).Items.ToArray();
        void Show() => Result = string.Join(Environment.NewLine, rows.Select(row => row.Text));
        Show();
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row.Status != ApiResult.Faults.Missing) continue;
            // The title is the pair's line from the list: names repeat, so only the whole line tells which pair the folder is for.
            if (dialogs.PickFolder(null, listed.Items.Single(line => line.Pair == row.Pair).Text) is { } folder)
            {
                var reply = await Send(new(Listed: listed, Pair: row.Pair, Local: folder));
                rows[i] = ApiExchange.Optional<Page<RestoreRow>>(reply)?.Items.Single() ?? row with { Text = HostOutcomeText.ForPair(row.Name, reply) };
            }
            else
            {
                LogFiles.Result(nameof(BackupRestore), LogFiles.Stopped, detail: row.Pair!);
                rows[i] = row with { Text = HostOutcomeText.ForPair(row.Name!, ClientText.Get(ClientKey.NoticeShortFailSkipped)) };
            }
            Show();
        }
    }
}
