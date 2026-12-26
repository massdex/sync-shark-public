using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Measures the private recovery bin and empties it after a question; its failure stays on its own row.</summary>
public sealed class RecoveryBin : ViewModelBase
{
    internal RecoveryBin(IStructuredHost? host, IDialogService? dialogs) =>
        Action = Bind(action => host == null ? Task.CompletedTask : Run(host, dialogs, action), _ => host != null);

    /// <summary>Previews retained bytes or asks before emptying the private bin.</summary>
    public AsyncRelayCommand Action { get; }

    /// <summary>Last measured logical size of retained files.</summary>
    public string? Size { get; private set; }

    private async Task Run(IStructuredHost host, IDialogService? dialogs, object? action)
    {
        ClearError();
        if (action == null) LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(ClientKey.SeeBinSize));
        var method = HostMethods.Named(CommandKeys.BinEmpty);
        await Measure(host, method);
        if (action == null || dialogs?.Confirm(new(ClientText.Get(ClientKey.EmptyBinNow), ClientText.Get(ClientKey.EmptyBinWarning),
            ClientText.Get(ClientKey.EmptyBinNow), ClientText.Get(ClientKey.Cancel), true)) != true) return;
        string? failure = null;
        try
        {
            var reply = await host.Call(method, new EmptyBin(false));
            if (!reply.IsOk()) failure = HostOutcomeText.Display(reply);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = Report(error); }
        try { await Measure(host, method); }
        catch (Exception error) when (failure != null) { failure += Environment.NewLine + Report(error); }
        ErrorMessage = failure;
    }

    private async Task Measure(IStructuredHost host, string method)
    {
        var result = await host.Call(method, new EmptyBin(true));
        Size = result.IsOk() && ApiExchange.Optional<long?>(result) is { } bytes ? ClientText.Format(ClientKey.BinBytes, ClientText.FormatSize((ulong)bytes)) : null;
        OnPropertyChanged(nameof(Size));
        if (Size == null) throw new InvalidOperationException(result.IsOk() ? ClientText.Get(ClientKey.SyncSharkDidNotComplete) : HostOutcomeText.Display(result));
    }
}
