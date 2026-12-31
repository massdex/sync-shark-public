using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Shows the size of one recovery bin that the host keeps, counts it again and empties it after a question; its failures stay in its own row.</summary>
public sealed class RecoveryBin : ViewModelBase
{
    private readonly IStructuredHost? host;
    private ApiResult? refused, unread;
    private Task reads = Task.CompletedTask;
    private readonly Action<IReadOnlyList<PrivateBinSize>>? listed;
    private bool shown, again, several;
    private int waits, asking;

    internal RecoveryBin(IStructuredHost? host, IDialogService? dialogs, IExternalActions? external = null, string? place = null, Action<IReadOnlyList<PrivateBinSize>>? listed = null)
    {
        this.host = host;
        this.listed = listed;
        Place = place ?? Folder;
        Action = Bind(_ => Empty(dialogs), _ => host != null);
        Refresh = Bind(_ =>
        {
            LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(EmptyBin.Recount));
            return Read(recount: true);
        }, _ => host != null && !Action.IsExecuting);
        Action.CanExecuteChanged += (_, _) => Refresh.RaiseCanExecuteChanged();
        Refresh.CanExecuteChanged += (_, _) => OnPropertyChanged(nameof(Loading));
        OpenFolder = Command(() => external?.OpenLocalFolder(Place));
    }

    /// <summary>The bin on the drive of the user's local application data.</summary>
    public static string Folder { get; } = ResourceNames.RecoveryRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>The folder of this bin.</summary>
    public string Place { get; }

    /// <summary>Whether the page shows more bins than this one, so that each row and its buttons say their folder.</summary>
    public bool Several
    {
        get => several;
        internal set
        {
            if (SetProperty(ref several, value)) OnPropertyChanged(string.Empty);
        }
    }

    /// <summary>What a screen reader calls the folder button.</summary>
    public string OpenName => Named(ClientKey.OpenLocalFolder);

    /// <summary>What a screen reader calls the refresh sign.</summary>
    public string RefreshName => Named(ClientKey.Refresh);

    /// <summary>What a screen reader calls the button that empties the bin.</summary>
    public string EmptyName => Named(ClientKey.EmptyBinNow);

    private string Named(ClientKey key) => several ? string.Join(' ', ClientText.Get(key), Place) : ClientText.Get(key);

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

    /// <summary>Whether this row neither works nor waits after a failure, where a lost service still lets it ask for all rows or take a number that another one got.</summary>
    internal bool Free => asking == 0 && reads.IsCompleted && (unread == null || ServiceGone(unread));

    // One read at a time and in the order asked, so that the newest answer stands; a read that still waits also serves those asked after it.
    private Task Read(bool recount = false) => host == null || again && !recount ? reads : reads = Next(reads, recount);

    private static bool ServiceGone(ApiResult? answer) => answer != null && (answer.Status == ApiResult.Unknown || answer.NothingDone());

    // Not by itself after a count that failed, which could then run without end. A lost service has not failed to count.
    private async Task Next(Task before, bool recount)
    {
        again = true;
        await before;
        again = false;
        if (recount || unread == null || ServiceGone(unread)) await Ask(new(true, recount, Place));
    }

    private async Task Empty(IDialogService? dialogs)
    {
        if (dialogs?.Confirm(new(ClientText.Get(ClientKey.EmptyBinNow),
            string.Join(Environment.NewLine, ClientText.Get(ClientKey.EmptyBinWarning), Place),
            ClientText.Get(ClientKey.EmptyBinNow), ClientText.Get(ClientKey.Cancel), true)) != true) return;
        await Ask(new(false, Folder: Place));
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
        asking++;
        OnPropertyChanged(nameof(Loading));
        ApiResult reply;
        try
        {
            reply = await host!.Call(HostMethods.Named(CommandKeys.BinEmpty), request);
            if (request.Preview) Learn(reply);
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
        asking--;
        OnPropertyChanged(nameof(Loading));
    }

    private void Tell() => ErrorMessage = refused == null && unread == null ? null
        : string.Join(Environment.NewLine, new[] { refused, unread }.OfType<ApiResult>().Select(HostOutcomeText.Display));

    // A failed count too tells which bins there are. Where none is, nothing has been deleted yet; where only others are, this row goes.
    private void Learn(ApiResult reply)
    {
        var bins = ApiExchange.Optional<PrivateBinSize[]>(reply);
        if (bins != null) listed?.Invoke(bins);
        if (!reply.IsOk()) return;
        var own = bins?.FirstOrDefault(bin => bin.Folder.Equals(Place, StringComparison.OrdinalIgnoreCase));
        if (own != null || bins is not { Length: > 0 }) Measure(bins is [] ? 0 : own?.Bytes);
    }

    /// <summary>Takes the number that another row was told, which also shows that the service is there again.</summary>
    internal void Take(long bytes)
    {
        if (ServiceGone(refused)) refused = null;
        if (ServiceGone(unread)) unread = null;
        Tell();
        Measure(bytes);
    }

    private void Measure(long? bytes)
    {
        Size = ClientText.FormatSize((ulong)(bytes ?? throw new InvalidOperationException(ClientText.Get(ClientKey.SyncSharkDidNotComplete))));
        OnPropertyChanged(nameof(Size));
    }
}
