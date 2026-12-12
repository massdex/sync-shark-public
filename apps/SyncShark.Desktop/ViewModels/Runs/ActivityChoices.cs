using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>The activity filter's click options; <see cref="ActivityMatch"/> owns what the checked ones mean.</summary>
public sealed class ActivityChoices
{
    private readonly HashSet<string> operations = [];
    private readonly HashSet<FileGroup> types = [];
    private bool clearing;
    public IReadOnlyList<ActivityChoice> Operations { get; }
    public IReadOnlyList<ActivityChoice> FileTypes { get; }
    internal IReadOnlySet<string> SelectedOperations=>operations;
    internal IReadOnlySet<FileGroup> SelectedTypes=>types;
    internal bool Active => operations.Count != 0 || types.Count != 0;

    internal ActivityChoices(Action changed)
    {
        ActivityChoice Option<T>(HashSet<T> selected, T id, string key, string icon) => new(DesktopText.Get(key),icon,on => {
            if (on) selected.Add(id); else selected.Remove(id);
            if (!clearing) changed();
        });
        Operations = ActivityMatch.Operations.Select(op => Option(operations,op.Key,op.Key,op.Icon)).ToArray();
        FileTypes = Enum.GetValues<FileGroup>().Select(type => Option(types,type,nameof(FileGroup) + type,type.ToString())).ToArray();
    }

    internal void Clear()
    {
        clearing = true;
        foreach (var item in Operations.Concat(FileTypes)) item.Selected = false;
        clearing = false;
    }
    internal bool Matches(global::SyncShark.Cli.Shared.RunEvent item) => ActivityMatch.Matches(item, operations, types);
}
