
namespace Massdex.SyncShark.Desktop.Services;

/// <summary>One confirmation the Desktop asks before a change the user may not intend.</summary>
public sealed record ConfirmRequest(
    string Title,
    string Message,
    string ConfirmText,
    string CancelText,
    bool IsDestructive, string? AlternateText = null, bool IsAlternateDestructive = false, ViewModels.FolderPairs.SyncChoices? Choices=null)
{
    /// <summary>Deleting a refused PC version, naming its pair and its full path.</summary>
    internal static ConfirmRequest DeletePcFile(string label, string pair, string path) => new(label,
        ClientText.Format(ClientKey.DeleteConfirmation, pair, path, Text.DesktopText.Device), label, ClientText.Get(ClientKey.Cancel), true);

    /// <summary>A change to one pair, naming it and its folders.</summary>
    internal static ConfirmRequest ForPair(PairDef pair, ClientKey label, ClientKey title, ViewModels.FolderPairs.SyncChoices? choices = null) => new(ClientText.Get(title),
        string.Join(Environment.NewLine, ClientText.Get(label), pair.Name, pair.LocalRoot, pair.RemoteRoot), ClientText.Get(ClientKey.ConfirmChange), ClientText.Get(ClientKey.Cancel), true, Choices: choices);

    /// <summary>Keeping a pair's roots, or, given first-sync choices, starting it afresh.</summary>
    internal static ConfirmRequest Roots(PairDef pair, ViewModels.FolderPairs.SyncChoices? choices) => choices == null
        ? ForPair(pair, ClientKey.ConfirmKeepRoots, ClientKey.ConfirmKeepRootsTitle) : ForPair(pair, ClientKey.ConfirmResetRoots, ClientKey.ConfirmResetRootsTitle, choices);

    /// <summary>Adds the Google Drive trial warning after the folders when the pair is a Google Drive pair.</summary>
    internal static ConfirmRequest WithDriveWarning(ConfirmRequest question, PairDef pair) => ClientText.Service(pair) != ClientKey.GoogleDrive
        ? question : question with { Message = string.Join(Environment.NewLine, question.Message, ClientText.Get(ClientKey.GoogleDriveTrialWarning)) };

    /// <summary>Asks to keep or reset a pair's roots and sends it. A Yes to Reset, or to the download it needs, counts as No when the stopped pair has recovered meanwhile; the log says so. A notice tells of a stopped pair; the editor can also start a healthy one afresh.</summary>
    internal static async Task<ApiResult> AskRoots(IDialogService dialogs, Host.IStructuredHost host, PairDef pair, ViewModels.FolderPairs.SyncChoices? choices, Func<bool, Task<ApiResult>> send, bool fromNotice = false)
    {
        bool Stopped() => host.Pairs.Any(p => p.Definition.Id == pair.Id && p.Definition.LastError != null);
        var stopped = fromNotice || Stopped();
        return Confirm(Roots(pair, choices)) ? await SendOrAskDownload(Confirm, send) : new(ApiResult.Cancelled);

        bool Confirm(ConfirmRequest question)
        {
            if (!dialogs.Confirm(question)) return false;
            if (choices == null || !stopped || Stopped()) return true;
            global::SyncShark.Cli.Shared.LogFiles.Result(Host.HostMethods.PairAcceptRoots, ApiResult.Faults.Stale, detail: pair.Id);
            return false;
        }
    }

    /// <summary>Sends a change to a pair. When the host answers that online-only files must be downloaded first, asks that question and sends the change again on Yes.</summary>
    internal static async Task<ApiResult> SendOrAskDownload(Func<ConfirmRequest, bool> confirm, Func<bool, Task<ApiResult>> send)
    {
        var reply = await send(false);
        if (reply is not { Status: ApiResult.Choice, Reason: { } question }) return reply;
        return confirm(new(ClientText.Get(ClientKey.OnlineOnlyDownloadTitle), question, ClientText.Get(ClientKey.FilesDownload), ClientText.Get(ClientKey.Cancel), false))
            ? await send(true) : new(ApiResult.Cancelled);
    }
}
