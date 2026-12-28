namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>What <see cref="ActivityPages"/> reads from the screen that shows them, and what it tells that screen.</summary>
internal interface IActivityView
{
    /// <summary>The chosen filters as a first page request, or null while nothing can be read.</summary>
    ActivityRequest? Selection { get; }
    IReadOnlyCollection<PairInfo> Pairs { get; }
    (int First,int Count) Viewport { get; }
    DateTime Today { get; }
    /// <summary>A page was accepted, with what the host says is missing from it; its change follows.</summary>
    void Accepted(TextKey? missing);
    /// <summary>The rows or the state changed.</summary>
    void Changed();
    /// <summary>Only the byte counts of the working files changed.</summary>
    void Sampled();
}
