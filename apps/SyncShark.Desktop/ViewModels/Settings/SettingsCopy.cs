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

    internal SettingsCopy(IStructuredHost? host, IDialogService? dialogs)
    {
        Save = Bind(_ => SaveAsync(host!, dialogs!), _ => host != null && dialogs != null);
        Restore = Bind(_ => RestoreAsync(host!, dialogs!), _ => host != null && dialogs != null);
    }

    /// <summary>Saves a copy in a chosen folder.</summary>
    public AsyncRelayCommand Save { get; }

    /// <summary>Lists a chosen copy, then restores it once confirmed.</summary>
    public AsyncRelayCommand Restore { get; }

    /// <summary>Where the copy was saved, or one line for each restored pair.</summary>
    public string? Result { get => result; private set => SetProperty(ref result, value); }

    private async Task SaveAsync(IStructuredHost host, IDialogService dialogs)
    {
        Result = null;
        ClearError();
        if (dialogs.PickFolder(null) is not { } folder) return;
        var reply = await host.Call(HostMethods.For<BackupSave>(),
            new BackupSave(Path.Combine(folder, global::SyncShark.Core.Contracts.ResourceNames.SettingsFile)));
        if (!reply.IsOk()) throw new InvalidOperationException(HostOutcomeText.Display(reply));
        Result = ClientText.Format(ClientKey.BackupSaved, HostOutcomeText.Data<string>(reply));
    }

    // Nothing changes before the listed file is confirmed; its hash keeps every later call on that same file.
    private async Task RestoreAsync(IStructuredHost host, IDialogService dialogs)
    {
        Result = null;
        ClearError();
        if (dialogs.PickFile(null) is not { } path) return;
        Task<ApiResult> Send(BackupRestore request) => host.Call(HostMethods.For<BackupRestore>(), request);
        static Page<RestoreRow> Rows(ApiResult reply) => HostOutcomeText.Data<Page<RestoreRow>>(reply) ?? throw new InvalidOperationException(HostOutcomeText.Display(reply));
        var listed = Rows(await Send(new(path, Preview: true)));
        var title = ClientText.Get(ClientKey.FilesRestore);
        if (!dialogs.Confirm(new(title, string.Join(Environment.NewLine, listed.Items.Select(row => row.Text)), title,
            ClientText.Get(ClientKey.Cancel), false))) return;
        var confirmed = new BackupRestore(path, Hash: listed.Next);
        var rows = Rows(await Send(confirmed)).Items.ToArray();
        void Show() => Result = string.Join(Environment.NewLine, rows.Select(row => row.Text));
        Show();
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row.Status != ApiResult.Faults.Missing) continue;
            // The title is the pair's line from the list: names repeat, so only the whole line tells which pair the folder is for.
            if (dialogs.PickFolder(null, listed.Items.Single(line => line.Pair == row.Pair).Text) is { } folder)
            {
                var reply = await Send(confirmed with { Pair = row.Pair, Local = folder });
                rows[i] = HostOutcomeText.Data<Page<RestoreRow>>(reply)?.Items.Single() ?? row with { Text = HostOutcomeText.ForPair(row.Name, reply) };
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
