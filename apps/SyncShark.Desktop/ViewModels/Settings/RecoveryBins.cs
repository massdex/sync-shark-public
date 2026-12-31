using System.Collections.ObjectModel;
using SyncShark.Core.Contracts;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>The recovery bins that the page shows: one row for each bin that the host last told, in its order. Each row works for itself, so what happens in one leaves the others alone.</summary>
public sealed class RecoveryBins : ObservableObject
{
    private readonly Func<string, RecoveryBin> create;
    private bool shown;

    internal RecoveryBins(IStructuredHost? host, IDialogService? dialogs, IExternalActions? external)
    {
        create = folder => new(host, dialogs, external, folder, Fit);
        Rows = [create(RecoveryBin.Folder)];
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

    /// <summary>Asks once for the sizes at a new status: every answer tells all bins.</summary>
    internal void Follow() => (Rows.FirstOrDefault(row => row.Free) ?? Rows[0]).Follow();

    private void Fit(IReadOnlyList<PrivateBinSize> bins)
    {
        foreach (var row in Rows.Where(row => row.Free).ToArray())
            if (bins.FirstOrDefault(bin => bin.Folder.Equals(row.Place, StringComparison.OrdinalIgnoreCase)) is { } told)
            {
                if (told.Bytes == null) row.Follow();
                else row.Take(told.Bytes.Value);
            }
        string[] folders = bins.Count == 0 ? [RecoveryBin.Folder] : [.. bins.Select(bin => bin.Folder)];
        if (folders.SequenceEqual(Rows.Select(row => row.Place), StringComparer.OrdinalIgnoreCase)) return;
        var before = Rows.ToArray();
        for (var i = 0; i < folders.Length; i++)
        {
            var row = before.FirstOrDefault(row => row.Place.Equals(folders[i], StringComparison.OrdinalIgnoreCase));
            if (row == null) Rows.Insert(i, create(folders[i]));
            else Rows.Move(Rows.IndexOf(row), i);
        }
        while (Rows.Count > folders.Length) Rows.RemoveAt(folders.Length);
        foreach (var gone in before.Except(Rows)) gone.Show(false);
        foreach (var row in Rows) row.Several = Several;
        OnPropertyChanged(nameof(Several));
        foreach (var added in Rows.Except(before).ToArray()) added.Show(shown);
    }
}
