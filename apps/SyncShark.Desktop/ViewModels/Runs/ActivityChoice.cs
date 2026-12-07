using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>One selectable icon and label in the activity filter.</summary>
public sealed class ActivityChoice(string key, string icon, Action<bool> change) : ObservableObject
{
    private bool selected;
    public string Label { get; } = DesktopText.Get(key);
    public string Icon { get; } = icon;
    public bool Selected { get => selected; set { if (SetProperty(ref selected,value)) change(value); } }
}
