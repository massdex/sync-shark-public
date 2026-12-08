using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>Retains the list container when the host updates a pair snapshot.</summary>
public sealed class PairRow(PairInfo initial) : ObservableObject
{
    private PairInfo facts=initial;
    /// <summary>The latest snapshot for this row.</summary>
    public PairInfo Facts { get=>facts; internal set=>SetProperty(ref facts,value); }
}
