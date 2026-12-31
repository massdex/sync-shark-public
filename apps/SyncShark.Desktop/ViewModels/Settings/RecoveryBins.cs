using System.Collections.ObjectModel;
using SyncShark.Core.Contracts;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>The recovery bins that the page shows: one row for each bin that the host last told, in its order. Each row works for itself, so what happens in one leaves the others alone.</summary>
public sealed class RecoveryBins : ObservableObject
{
    private readonly Func<PrivateBinSize, RecoveryBin> create;
    private bool shown;

    internal RecoveryBins(IStructuredHost? host, IDialogService? dialogs, IExternalActions? external)
    {
        create = bin => new(host, dialogs, external, bin, Fit);
        Rows = [create(new(RecoveryBin.Folder, null))];
    }

    /// <summary>The bins, never none: the one on the drive of the user's local application data stands there until another is told.</summary>
    public ObservableCollection<RecoveryBin> Rows { get; }

    /// <summary>Whether there is more than one bin.</summary>
    public bool Several => Rows.Count > 1;

    /// <summary>Asks for the sizes when the group comes into view.</summary>
    internal void Show(bool visible)
    {
        shown = visible;
        foreach (var row in Rows.ToArray()) row.Show(visible);
    }

    /// <summary>Has each row ask for its size at a new status.</summary>
    internal void Follow()
    {
        foreach (var row in Rows.ToArray()) row.Follow();
    }

    private void Fit(IReadOnlyList<PrivateBinSize> bins)
    {
        if (bins.Count == 0) bins = [new(RecoveryBin.Folder, null)];
        if (bins.Count == Rows.Count && bins.Zip(Rows).All(pair => pair.Second.Is(pair.First))) return;
        var before = Rows.ToArray();
        for (var i = 0; i < bins.Count; i++)
        {
            var row = before.FirstOrDefault(row => row.Is(bins[i]));
            if (row == null) Rows.Insert(i, create(bins[i]));
            else Rows.Move(Rows.IndexOf(row), i);
        }
        while (Rows.Count > bins.Count) Rows.RemoveAt(bins.Count);
        foreach (var gone in before.Except(Rows)) gone.Show(false);
        foreach (var row in Rows) row.Several = Several;
        OnPropertyChanged(nameof(Several));
        foreach (var added in Rows.Except(before).ToArray()) added.Show(shown);
    }
}
