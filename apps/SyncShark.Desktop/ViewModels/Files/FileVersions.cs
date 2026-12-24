using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.Files;

/// <summary>Reads one file's kept versions; the page supplies the row with its commands.</summary>
public sealed class FileVersions : ObservableObject
{
    private readonly IStructuredHost host;
    private readonly Func<RevisionEntry, VersionRow> row;
    private CancellationTokenSource? reading;

    internal FileVersions(IStructuredHost host, Func<RevisionEntry, VersionRow> row)
    {
        this.host = host;
        this.row = row;
    }

    /// <summary>The versions read last, newest first as Dropbox lists them.</summary>
    public VersionRow[] Rows { get; private set; } = [];

    /// <summary>Whether further revisions are available from the provider.</summary>
    public bool More { get; private set; }

    internal void Clear()
    {
        reading?.Cancel();
        reading = null;
        Show([], false);
    }

    /// <summary>Reads the versions; returns why they could not be read, or null.</summary>
    internal async Task<string?> Read(string account, string path)
    {
        using var stop = new CancellationTokenSource();
        reading = stop;
        try
        {
            var reply = await host.Call(HostMethods.For<ItemRevisions>(), new ItemRevisions(account, path), stop.Token);
            if (stop.IsCancellationRequested) return null;
            if (HostOutcomeText.Data<RevisionList>(reply) is not { } versions) return HostOutcomeText.Display(reply);
            Show([.. versions.Items.Select(row)], versions.More);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            if (reading == stop) reading = null;
        }
        return null;
    }

    private void Show(VersionRow[] rows, bool more)
    {
        (Rows, More) = (rows, more);
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(More));
    }
}
