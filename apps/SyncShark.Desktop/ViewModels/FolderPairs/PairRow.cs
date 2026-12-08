using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>Retains the list container when the host updates a pair snapshot.</summary>
public sealed class PairRow(PairInfo initial) : ObservableObject
{
    private PairInfo facts=initial;
    /// <summary>The latest snapshot for this row.</summary>
    public PairInfo Facts { get=>facts; internal set { if(SetProperty(ref facts,value)) { OnPropertyChanged(nameof(IsSaved)); OnPropertyChanged(nameof(SaveFirst)); } } }
    /// <summary>Whether the host has created this pair; actions on the pair itself need it.</summary>
    public bool IsSaved => facts.Definition.Id.Length!=0;
    /// <summary>Why a pair action is unavailable, or null when the pair is saved.</summary>
    public string? SaveFirst => IsSaved ? null : Text.DesktopText.Get("SavePairFirst");
}
