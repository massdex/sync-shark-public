using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>One sidebar entry and the view model it opens.</summary>
public sealed class NavigationItem : ObservableObject
{
    private bool enabled = true;

    /// <summary>Whether the page can be opened without losing its place in the rail.</summary>
    public bool IsEnabled { get => enabled; internal set => SetProperty(ref enabled, value); }

    /// <summary>Creates a navigation entry.</summary>
    public NavigationItem(string title, string iconName, object viewModel)
    {
        Title = title;
        IconName = iconName;
        ViewModel = viewModel;
    }

    /// <summary>The word shown in the rail.</summary>
    public string Title { get; }

    /// <summary>The command glyph name for the rail.</summary>
    public string IconName { get; }

    /// <summary>The screen's view model.</summary>
    public object ViewModel { get; }
}
