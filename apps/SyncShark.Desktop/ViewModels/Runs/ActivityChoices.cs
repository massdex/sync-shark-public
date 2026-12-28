
namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>The activity filter's click options; <see cref="ActivityMatch"/> owns what the checked ones mean.</summary>
public sealed class ActivityChoices : Presentation.ObservableObject
{
    private readonly HashSet<string> operations = [];
    private readonly HashSet<FileGroup> types = [];
    private bool clearing;
    private readonly Action changed;
    private string word = Text.DesktopText.Device;
    public IReadOnlyList<ActivityChoice> Operations { get; private set; }
    public IReadOnlyList<ActivityChoice> FileTypes { get; }
    internal IReadOnlySet<string> SelectedOperations=>operations;
    internal IReadOnlySet<FileGroup> SelectedTypes=>types;
    internal bool Active => operations.Count != 0 || types.Count != 0;

    internal ActivityChoices(Action changed)
    {
        this.changed = changed;
        Operations = Labels();
        FileTypes = Enum.GetValues<FileGroup>().Select(type => Option(types,type,nameof(FileGroup) + type,type.ToString())).ToArray();
    }

    internal bool UseDevice(string? device)
    {
        var label = string.IsNullOrEmpty(device) ? Text.DesktopText.Device : device;
        if (word == label) return false;
        word = label;
        Operations = Labels();
        OnPropertyChanged(nameof(Operations));
        return true;
    }

    private ActivityChoice[] Labels() => [.. ActivityMatch.Operations.Select(op => Option(operations,op.Key,op.Key,op.Icon))];
    private ActivityChoice Option<T>(HashSet<T> selected, T id, string key, string icon) => new(ClientText.Format(key,word),icon,on => {
        if (on) selected.Add(id); else selected.Remove(id);
        if (!clearing) changed();
    }, selected.Contains(id));

    internal void Clear()
    {
        clearing = true;
        foreach (var item in Operations.Concat(FileTypes)) item.Selected = false;
        clearing = false;
    }
    internal bool Matches(global::SyncShark.Cli.Shared.RunEvent item) => ActivityMatch.Matches(item, operations, types);
}
