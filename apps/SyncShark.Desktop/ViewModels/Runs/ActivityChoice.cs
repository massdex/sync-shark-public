using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>One selectable icon and label in an activity or notices filter.</summary>
public sealed class ActivityChoice(string label, string icon, Action<bool> change, bool selected = false) : ObservableObject
{
    private bool selected = selected;
    public string Label { get; } = label;
    public string Icon { get; } = icon;
    public bool Selected { get => selected; set { if (SetProperty(ref selected,value)) change(value); } }
}
