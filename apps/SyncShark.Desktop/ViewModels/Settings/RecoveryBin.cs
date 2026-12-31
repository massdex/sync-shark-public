using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Shows the size of the recovery bin that the host keeps, counts it again and empties it after a question; its failures stay in its own group.</summary>
public sealed class RecoveryBin : ViewModelBase
{
    private readonly IStructuredHost? host;
    private ApiResult? refused, unread;
    private Task reads = Task.CompletedTask;
    private bool shown, again;
    private int waits;

    internal RecoveryBin(IStructuredHost? host, IDialogService? dialogs, IExternalActions? external = null)
    {
        this.host = host;
        Action = Bind(_ => Empty(dialogs), _ => host != null);
        Refresh = Bind(_ =>
        {
            LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(EmptyBin.Recount));
            return Read(recount: true);
        }, _ => host != null && !Action.IsExecuting);
        Action.CanExecuteChanged += (_, _) => Refresh.RaiseCanExecuteChanged();
        Refresh.CanExecuteChanged += (_, _) => OnPropertyChanged(nameof(Loading));
        OpenFolder = Command(() => external?.OpenLocalFolder(Folder));
    }

    /// <summary>The bin on the drive of the user's local application data.</summary>
    public static string Folder { get; } = global::SyncShark.Core.Contracts.ResourceNames.RecoveryRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>Asks before emptying the bin.</summary>
    public AsyncRelayCommand Action { get; }

    /// <summary>Has the bin counted again.</summary>
    public AsyncRelayCommand Refresh { get; }

    /// <summary>Opens the bin's folder.</summary>
    public AsyncRelayCommand OpenFolder { get; }

    /// <summary>The last size the host told, or null before the first.</summary>
    public string? Size { get; private set; }

    /// <summary>Whether a count or an emptying runs, or the first size is still awaited.</summary>
    public bool Loading => waits > 0 || Refresh.IsExecuting;

    /// <summary>Asks for the size when the group comes into view.</summary>
    internal void Show(bool visible)
    {
        shown = visible;
        if (!shown) return;
        unread = null;
        _ = Read();
    }

    /// <summary>Asks for the size at a new status.</summary>
    internal void Follow()
    {
        if (shown) _ = Read();
    }

    // One read at a time and in the order asked, so that the newest answer stands; a read that still waits also serves those asked after it.
    private Task Read(bool recount = false) => host == null || again && !recount ? reads : reads = Next(reads, recount);

    private static bool ServiceGone(ApiResult? answer) => answer != null && (answer.Status == ApiResult.Unknown || answer.NothingDone());

    // Not by itself after a count that failed, which could then run without end. A lost service has not failed to count.
    private async Task Next(Task before, bool recount)
    {
        again = true;
        await before;
        again = false;
        if (recount || unread == null || ServiceGone(unread)) await Ask(new(true, recount));
    }

    private async Task Empty(IDialogService? dialogs)
    {
        if (dialogs?.Confirm(new(ClientText.Get(ClientKey.EmptyBinNow),
            string.Join(' ', ClientText.Get(ClientKey.EmptyBinWarning), ClientText.Get(ClientKey.EmptyBinAllDrives)),
            ClientText.Get(ClientKey.EmptyBinNow), ClientText.Get(ClientKey.Cancel), true)) != true) return;
        await Ask(new(false));
        unread = null;
        _ = Read();
    }

    // A press clears what the last read told, and an emptying also what the last one could not delete. A read shows the loader only while there is no size yet.
    private async Task Ask(EmptyBin request)
    {
        var wait = !request.Preview || Size == null ? 1 : 0;
        if (!request.Preview) refused = null;
        if (!request.Preview || request.Recount) unread = null;
        Tell();
        waits += wait;
        OnPropertyChanged(nameof(Loading));
        ApiResult reply;
        try
        {
            reply = await host!.Call(HostMethods.Named(CommandKeys.BinEmpty), request);
            if (request.Preview && reply.IsOk()) Measure(ApiExchange.Optional<long?>(reply));
        }
        catch (Exception error) when (error is not OutOfMemoryException) { reply = new(ApiResult.Failed, Reason: Report(error)); }
        var failure = reply.IsOk() ? null : reply;
        if (!request.Preview) refused = failure;
        else
        {
            unread = failure;
            if (failure == null && ServiceGone(refused)) refused = null;
        }
        Tell();
        waits -= wait;
        OnPropertyChanged(nameof(Loading));
    }

    private void Tell() => ErrorMessage = refused == null && unread == null ? null
        : string.Join(Environment.NewLine, new[] { refused, unread }.OfType<ApiResult>().Select(HostOutcomeText.Display));

    private void Measure(long? bytes)
    {
        Size = ClientText.FormatSize((ulong)(bytes ?? throw new InvalidOperationException(ClientText.Get(ClientKey.SyncSharkDidNotComplete))));
        OnPropertyChanged(nameof(Size));
    }
}
