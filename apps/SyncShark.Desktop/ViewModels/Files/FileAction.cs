using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Files;

/// <summary>Shows one file operation and its commands.</summary>
public sealed class FileAction : ViewModelBase
{
    private readonly ClientKey label;
    private readonly FileJob job;

    /// <summary>Displays totals for completed, failed, unknown and cancelled items.</summary>
    public string Title => job.Totals(ClientText.Get(label));

    /// <summary>Displays the path and reason for each reported problem.</summary>
    public string Problems => job.Problems;

    /// <summary>Cancels unfinished work.</summary>
    public AsyncRelayCommand Cancel { get; }

    /// <summary>Retries the failed items.</summary>
    public AsyncRelayCommand Retry { get; }

    /// <summary>Removes this operation from the activity list.</summary>
    public AsyncRelayCommand Dismiss { get; }

    internal FileAction(FilesViewModel page, string method, ClientKey label)
    {
        this.label = label;
        job = new(method, (request, output, ct) => page.host.StreamAsync(method, (object)request, output, ct),
            links => page.external.CopyText(string.Join(Environment.NewLine, links)),
            () => { if (method != HostMethods.For<ItemLink>() && method != HostMethods.For<ItemDownload>()) page.ShowChanges(); });
        Cancel = Command(() => job.Cancel(), () => job.Running);
        Dismiss = Command(() => page.Actions.Remove(this), () => !job.Running);
        Retry = Command(() => page.Allowed([.. job.Retryable]) ? job.Run() : Task.CompletedTask, () => job.CanRetry);
        job.Counted += () => OnPropertyChanged(nameof(Title));
        job.Changed += Changed;
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Problems));
        Cancel.RaiseCanExecuteChanged();
        Retry.RaiseCanExecuteChanged();
        Dismiss.RaiseCanExecuteChanged();
    }

    internal Task Run(IFileSelection request) => job.Run(request);
}
