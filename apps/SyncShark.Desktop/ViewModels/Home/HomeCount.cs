using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Home;

/// <summary>One Home change count: its run-history category, which also opens Activity filtered to it, its label and its number.</summary>
public sealed class HomeCount(int category, string label) : ObservableObject
{
    private long? count;
    public int Category { get; } = category;
    public string Label { get; } = label;
    /// <summary>The number of changes, or null when it is not known.</summary>
    public long? Count { get => count; internal set => SetProperty(ref count, value); }
}
